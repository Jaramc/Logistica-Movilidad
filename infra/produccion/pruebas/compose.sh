#!/usr/bin/env bash
# docker compose con el .env y los secretos del entorno de prueba local.
#   infra/produccion/pruebas/compose.sh ps
#   infra/produccion/pruebas/compose.sh logs -f api
set -euo pipefail
# shellcheck source=comun.sh
source "$(dirname "$0")/comun.sh"
exec "${COMPOSE[@]}" "$@"
