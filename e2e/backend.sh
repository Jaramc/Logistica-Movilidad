#!/usr/bin/env bash
# Arranca o reinicia solo el backend del entorno E2E (el que levantó e2e/levantar.sh).
#
#   e2e/backend.sh arrancar                         # lo usa levantar.sh
#   e2e/backend.sh reiniciar [--limites-produccion] # lo usan las pruebas de autenticación (bloque 4)
#
# --limites-produccion: LoginPorIp y LoginPorUsuario con los valores de producción
# (LimitePeticionesOptions: 5 por minuto) en vez de los de appsettings.E2E.json.
# Reiniciar borra lo que vive en memoria: el falso de SharePoint, el reloj adelantado y los
# contadores del límite de peticiones. La base y las sesiones (llaves de Data Protection) se conservan.
set -euo pipefail

RAIZ="$(cd "$(dirname "$0")/.." && pwd)"
ESTADO="$RAIZ/e2e/.estado"
ACCION="${1:-}"
LIMITES_PRODUCCION=0
[[ "${2:-}" == "--limites-produccion" ]] && LIMITES_PRODUCCION=1

if [[ ! -f "$ESTADO/entorno" || ! -f "$ESTADO/backend.env" ]]; then
  echo "No hay entorno E2E levantado: ejecute e2e/levantar.sh." >&2
  exit 1
fi
# shellcheck disable=SC1091
source "$ESTADO/entorno"
# shellcheck disable=SC1091
source "$ESTADO/backend.env"

detener() {
  [[ -f "$ESTADO/backend.pid" ]] || return 0
  local pid
  pid="$(cat "$ESTADO/backend.pid")"
  if kill -0 "$pid" 2>/dev/null; then
    kill -TERM "$pid" 2>/dev/null
    for _ in $(seq 1 40); do kill -0 "$pid" 2>/dev/null || break; sleep 0.25; done
    kill -KILL "$pid" 2>/dev/null || true
  fi
  rm -f "$ESTADO/backend.pid"
}

arrancar() {
  local limites=()
  if (( LIMITES_PRODUCCION )); then
    limites=(LimitePeticiones__LoginPorIp=5 LimitePeticiones__LoginPorUsuario=5)
  fi
  (
    cd "$RAIZ/LogisticaBackend"
    env ASPNETCORE_ENVIRONMENT=E2E \
      ASPNETCORE_URLS="$E2E_URL_BACKEND" \
      ConnectionStrings__DefaultConnection="Host=127.0.0.1;Port=5433;Database=logistica_e2e;Username=e2e;Password=$E2E_POSTGRES_PASSWORD" \
      Almacen__Ruta="$ESTADO/almacen-e2e" \
      Seguridad__RutaClavesDataProtection="$ESTADO/claves-dp" \
      SharePoint__Habilitado=false \
      E2E__RutaFixtures="$RAIZ/LogisticaBackend.Tests/Fixtures" \
      LOGISTICA_E2E_SECRETO="$LOGISTICA_E2E_SECRETO" \
      ${limites[@]+"${limites[@]}"} \
      nohup dotnet bin/Release/net10.0/LogisticaBackend.dll >>"$ESTADO/backend.log" 2>&1 &
    echo $! >"$ESTADO/backend.pid"
  )
  local inicio=$SECONDS
  until curl -fsS "$E2E_URL_BACKEND/health/ready" >/dev/null 2>&1; do
    if (( SECONDS - inicio > 120 )); then
      echo "El backend E2E no respondió en 120 s." >&2
      tail -n 40 "$ESTADO/backend.log" >&2
      exit 1
    fi
    sleep 0.25
  done
  echo "  listo: backend ($(( SECONDS - inicio )) s$( (( LIMITES_PRODUCCION )) && echo ', límites de login de producción'))"
}

case "$ACCION" in
  arrancar) arrancar ;;
  reiniciar) detener; arrancar ;;
  *) echo "Uso: e2e/backend.sh arrancar|reiniciar [--limites-produccion]" >&2; exit 2 ;;
esac
