#!/usr/bin/env bash
# Apaga el entorno E2E: backend, vite preview y el PostgreSQL del perfil e2e (sus datos están en
# tmpfs y se pierden). Borra e2e/.estado (secreto, certificado exportado, almacén, logs).
# No toca el servicio de desarrollo de docker-compose.
set -uo pipefail

RAIZ="$(cd "$(dirname "$0")/.." && pwd)"
ESTADO="$RAIZ/e2e/.estado"

detener() { # detener <archivo-pid> <nombre>
  local archivo="$1" nombre="$2"
  [[ -f "$archivo" ]] || return 0
  local pid
  pid="$(cat "$archivo")"
  if kill -0 "$pid" 2>/dev/null; then
    # npx deja hijos (vite): se detiene el grupo completo.
    pkill -TERM -P "$pid" 2>/dev/null
    kill -TERM "$pid" 2>/dev/null
    for _ in $(seq 1 20); do kill -0 "$pid" 2>/dev/null || break; sleep 0.5; done
    kill -KILL "$pid" 2>/dev/null
  fi
  echo "  detenido: $nombre"
}

detener "$ESTADO/frontend.pid" "frontend (vite preview)"
detener "$ESTADO/backend.pid" "backend"

# Solo el servicio e2e: `down` también apagaría el de desarrollo. En el CI lo apaga GitHub Actions.
if [[ -z "${E2E_CONTENEDOR_POSTGRES:-}" ]]; then
  export E2E_POSTGRES_PASSWORD="${E2E_POSTGRES_PASSWORD:-apagando}"
  export POSTGRES_PASSWORD="${POSTGRES_PASSWORD:-no-se-usa-en-e2e}"
  docker compose -f "$RAIZ/docker-compose.yml" --profile e2e rm --stop --force --volumes postgres-e2e >/dev/null 2>&1
  echo "  detenido: PostgreSQL E2E"
fi

rm -rf "$ESTADO"
echo "Entorno E2E apagado."
