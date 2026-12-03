#!/usr/bin/env bash
# Levanta el entorno E2E aislado (PROMPT_E2E, bloque 1), todo en este equipo:
#   - PostgreSQL del perfil e2e de docker-compose (127.0.0.1:5433, base logistica_e2e, datos en tmpfs);
#   - backend con ASPNETCORE_ENVIRONMENT=E2E en http://127.0.0.1:5199 (falsos de SharePoint, Azure y reloj);
#   - frontend con `vite preview` del build en https://localhost:4173, que reenvía /api al backend.
# Genera en cada corrida el secreto del controlador de soporte y la contraseña de la base, y los deja
# en e2e/.estado/entorno (ignorado por git, permisos 600) para Playwright. Nada sale de localhost.
#
# Uso: e2e/levantar.sh [--sin-compilar]     Apagar: e2e/bajar.sh
#
# En el CI PostgreSQL es un servicio del job: con E2E_CONTENEDOR_POSTGRES (su id) y E2E_POSTGRES_PASSWORD no se
# levanta el de docker-compose. Debe estar igual en 127.0.0.1:5433, con el usuario e2e y la base logistica_e2e.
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
POSTGRES_EXTERNO="${E2E_CONTENEDOR_POSTGRES:-}"
if [[ -n "$POSTGRES_EXTERNO" && -z "${E2E_POSTGRES_PASSWORD:-}" ]]; then
  echo "Con E2E_CONTENEDOR_POSTGRES hay que definir E2E_POSTGRES_PASSWORD." >&2
  exit 1
fi
puertos=("$PUERTO_BACKEND" "$PUERTO_FRONTEND")
[[ -n "$POSTGRES_EXTERNO" ]] || puertos+=(5433)
for puerto in "${puertos[@]}"; do
  if lsof -nP -iTCP:"$puerto" -sTCP:LISTEN >/dev/null 2>&1; then
    echo "El puerto $puerto ya está en uso. Libérelo o ejecute e2e/bajar.sh." >&2
    exit 1
  fi
done

mkdir -p "$ESTADO/tls"
chmod 700 "$ESTADO"

# Secretos de esta corrida (nunca se escriben en el repositorio).
SECRETO="$(openssl rand -hex 32)"
[[ -n "$POSTGRES_EXTERNO" ]] || E2E_POSTGRES_PASSWORD="$(openssl rand -hex 24)"
export E2E_POSTGRES_PASSWORD
# docker compose interpola todo el archivo: el servicio de desarrollo exige POSTGRES_PASSWORD aunque
# no se levante. Si no hay .env, se le da un valor que nunca se usa.
export POSTGRES_PASSWORD="${POSTGRES_PASSWORD:-no-se-usa-en-e2e}"

umask 077
cat > "$ESTADO/entorno" <<EOF
LOGISTICA_E2E_SECRETO=$SECRETO
E2E_URL_FRONTEND=$URL_FRONTEND
E2E_URL_BACKEND=$URL_BACKEND
EOF
cat > "$ESTADO/backend.env" <<EOF
E2E_POSTGRES_PASSWORD=$E2E_POSTGRES_PASSWORD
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
if [[ -n "$POSTGRES_EXTERNO" ]]; then
  esperar "PostgreSQL del servicio" 60 docker exec "$POSTGRES_EXTERNO" pg_isready -U e2e -d logistica_e2e
else
  docker compose -f "$RAIZ/docker-compose.yml" --profile e2e up -d --wait postgres-e2e
fi

# Autofirmado y de un solo uso: `dotnet dev-certs` lee la clave del Llavero de macOS, que pide permiso y deja el script
# esperando. No se instala como confiable (Playwright usa ignoreHTTPSErrors); bajar.sh lo borra con e2e/.estado.
echo "2/4 Certificado autofirmado de localhost para vite preview"
(umask 077; openssl req -x509 -newkey rsa:2048 -nodes -days 2 -subj "/CN=localhost" -addext "subjectAltName=DNS:localhost,IP:127.0.0.1" \
  -keyout "$ESTADO/tls/localhost.key" -out "$ESTADO/tls/localhost.pem" 2>/dev/null)

if (( COMPILAR )); then
  echo "3/4 Compilando backend (Release) y frontend (build)"
  dotnet build "$RAIZ/LogisticaBackend/LogisticaBackend.csproj" -c Release -nologo -v quiet
  (cd "$RAIZ/LogisticaFrontend" && npm run build --silent)
else
  echo "3/4 Sin compilar (--sin-compilar)"
fi

echo "4/4 Backend ($URL_BACKEND) y frontend ($URL_FRONTEND)"
"$RAIZ/e2e/backend.sh" arrancar
(
  cd "$RAIZ/LogisticaFrontend"
  VITE_PROXY_TARGET="$URL_BACKEND" \
  E2E_TLS_CERT="$ESTADO/tls/localhost.pem" \
  E2E_TLS_KEY="$ESTADO/tls/localhost.key" \
    nohup npx vite preview >"$ESTADO/frontend.log" 2>&1 &
  echo $! >"$ESTADO/frontend.pid"
)

if ! esperar "frontend y proxy /api" 60 curl -fsSk -o /dev/null "$URL_FRONTEND/api/auth/antiforgery"; then
  tail -n 40 "$ESTADO/frontend.log" >&2
  exit 1
fi
echo "Entorno E2E listo: $URL_FRONTEND  (apagar con e2e/bajar.sh)"
