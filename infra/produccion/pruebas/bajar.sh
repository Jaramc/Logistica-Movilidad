#!/usr/bin/env bash
# Baja el stack de prueba. Con --borrar también borra los volúmenes y PRUEBA_DIR (secretos y respaldos de prueba).
set -euo pipefail
# shellcheck source=comun.sh
source "$(dirname "$0")/comun.sh"

if [[ ! -f "$LOGISTICA_ENV_FILE" ]]; then
  echo "No hay entorno de prueba en $PRUEBA_DIR."
  exit 0
fi
if [[ "${1:-}" == "--borrar" ]]; then
  "${COMPOSE[@]}" --profile herramientas down -v --remove-orphans
  rm -rf "$PRUEBA_DIR"
  echo "Stack, volúmenes y $PRUEBA_DIR borrados."
else
  "${COMPOSE[@]}" --profile herramientas down --remove-orphans
  echo "Stack detenido (los volúmenes se conservan; --borrar para quitarlos)."
fi
