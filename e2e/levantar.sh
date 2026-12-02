#!/usr/bin/env bash
# Levanta el entorno E2E aislado (PROMPT_E2E, bloque 1), todo en este equipo:
#   - PostgreSQL del perfil e2e de docker-compose (127.0.0.1:5433, base logistica_e2e, datos en tmpfs);
#   - backend con ASPNETCORE_ENVIRONMENT=E2E en http://127.0.0.1:5199 (falsos de SharePoint, Azure y reloj);
#   - frontend con `vite preview` del build en https://localhost:4173, que reenvía /api al backend.
# Genera en cada corrida el secreto del controlador de soporte y la contraseña de la base, y los deja
# en e2e/.estado/entorno (ignorado por git, permisos 600) para Playwright. Nada sale de localhost.
#
# Uso: e2e/levantar.sh [--sin-compilar]     Apagar: e2e/bajar.sh
set -euo pipefail

RAIZ="$(cd "$(dirname "$0")/.." && pwd)"
ESTADO="$RAIZ/e2e/.estado"
PUERTO_BACKEND=5199
PUERTO_FRONTEND=4173
URL_BACKEND="http://127.0.0.1:${PUERTO_BACKEND}"
URL_FRONTEND="https://localhost:${PUERTO_FRONTEND}"
COMPILAR=1
[[ "${1:-}" == "--sin-compilar" ]] && COMPILAR=0

if [[ -f "$ESTADO/backend.pid" || -f "$ESTADO/frontend.pid" ]]; then
  echo "Ya hay un entorno E2E levantado (o quedó a medias). Ejecute e2e/bajar.sh primero." >&2
  exit 1
fi
for puerto in "$PUERTO_BACKEND" "$PUERTO_FRONTEND" 5433; do
  if lsof -nP -iTCP:"$puerto" -sTCP:LISTEN >/dev/null 2>&1; then
    echo "El puerto $puerto ya está en uso. Libérelo o ejecute e2e/bajar.sh." >&2
    exit 1
  fi
done

mkdir -p "$ESTADO/tls"
chmod 700 "$ESTADO"

# Secretos de esta corrida (nunca se escriben en el repositorio).
SECRETO="$(openssl rand -hex 32)"
export E2E_POSTGRES_PASSWORD="$(openssl rand -hex 24)"
# docker compose interpola todo el archivo: el servicio de desarrollo exige POSTGRES_PASSWORD aunque
# no se levante. Si no hay .env, se le da un valor que nunca se usa.
export POSTGRES_PASSWORD="${POSTGRES_PASSWORD:-no-se-usa-en-e2e}"

umask 077
cat > "$ESTADO/entorno" <<EOF
LOGISTICA_E2E_SECRETO=$SECRETO
E2E_URL_FRONTEND=$URL_FRONTEND
E2E_URL_BACKEND=$URL_BACKEND
EOF
umask 022

esperar() { # esperar <descripción> <segundos> <comando...>
  local descripcion="$1" limite="$2"; shift 2
  local inicio=$SECONDS
  until "$@" >/dev/null 2>&1; do
    if (( SECONDS - inicio > limite )); then
      echo "Tiempo agotado esperando: $descripcion" >&2
      return 1
    fi
    sleep 1
  done
  echo "  listo: $descripcion ($(( SECONDS - inicio )) s)"
}

echo "1/4 PostgreSQL E2E (127.0.0.1:5433)"
docker compose -f "$RAIZ/docker-compose.yml" --profile e2e up -d --wait postgres-e2e

echo "2/4 Certificado de desarrollo para vite preview"
dotnet dev-certs https --export-path "$ESTADO/tls/localhost.pem" --format Pem --no-password >/dev/null

if (( COMPILAR )); then
  echo "3/4 Compilando backend (Release) y frontend (build)"
  dotnet build "$RAIZ/LogisticaBackend/LogisticaBackend.csproj" -c Release -nologo -v quiet
  (cd "$RAIZ/LogisticaFrontend" && npm run build --silent)
else
  echo "3/4 Sin compilar (--sin-compilar)"
fi

echo "4/4 Backend ($URL_BACKEND) y frontend ($URL_FRONTEND)"
(
  cd "$RAIZ/LogisticaBackend"
  ASPNETCORE_ENVIRONMENT=E2E \
  ASPNETCORE_URLS="$URL_BACKEND" \
  ConnectionStrings__DefaultConnection="Host=127.0.0.1;Port=5433;Database=logistica_e2e;Username=e2e;Password=$E2E_POSTGRES_PASSWORD" \
  Almacen__Ruta="$ESTADO/almacen-e2e" \
  Seguridad__RutaClavesDataProtection="$ESTADO/claves-dp" \
  SharePoint__Habilitado=false \
  E2E__RutaFixtures="$RAIZ/LogisticaBackend.Tests/Fixtures" \
  LOGISTICA_E2E_SECRETO="$SECRETO" \
    nohup dotnet bin/Release/net10.0/LogisticaBackend.dll >"$ESTADO/backend.log" 2>&1 &
  echo $! >"$ESTADO/backend.pid"
)
(
  cd "$RAIZ/LogisticaFrontend"
  VITE_PROXY_TARGET="$URL_BACKEND" \
  E2E_TLS_CERT="$ESTADO/tls/localhost.pem" \
  E2E_TLS_KEY="$ESTADO/tls/localhost.key" \
    nohup npx vite preview >"$ESTADO/frontend.log" 2>&1 &
  echo $! >"$ESTADO/frontend.pid"
)

if ! esperar "backend /health/ready" 120 curl -fsS "$URL_BACKEND/health/ready"; then
  tail -n 40 "$ESTADO/backend.log" >&2
  exit 1
fi
if ! esperar "frontend y proxy /api" 60 curl -fsSk -o /dev/null "$URL_FRONTEND/api/auth/antiforgery"; then
  tail -n 40 "$ESTADO/frontend.log" >&2
  exit 1
fi
echo "Entorno E2E listo: $URL_FRONTEND  (apagar con e2e/bajar.sh)"
