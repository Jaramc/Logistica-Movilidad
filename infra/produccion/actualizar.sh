#!/usr/bin/env bash
# Actualiza el servidor a una versión nueva (docs/despliegue.md, "Actualizar a una versión nueva").
#
#   infra/produccion/actualizar.sh                 # la última de main
#   infra/produccion/actualizar.sh <rama|tag|commit>
#
# 0. Revisa el .env (verificar-env.sh) y se detiene si falta algo.
# 1. Respaldo cifrado ANTES de tocar nada (el mismo del timer).
# 2. git pull / checkout de la versión pedida.
# 3. Construye las imágenes con la etiqueta del commit (VERSION en .env). Las anteriores se conservan:
#    volver atrás es poner la VERSION anterior (ver el documento).
# 4. Migraciones (como logistica_owner) y arranque. Espera a que la API y Caddy estén sanos.
set -euo pipefail

cd "$(dirname "$0")"
ENV_FILE="${LOGISTICA_ENV_FILE:-.env}"
bash ./verificar-env.sh "$ENV_FILE"
compose=(docker compose -f docker-compose.prod.yml --env-file "$ENV_FILE")
destino="${1:-main}"

anterior="$(grep -E '^VERSION=' "$ENV_FILE" | cut -d= -f2)"
echo "Versión actual: ${anterior:-desconocida}"

echo "1/5 Respaldo previo"
if [[ -r /etc/logistica/respaldo.conf ]]; then
  sudo systemctl start logistica-respaldo.service
  sudo systemctl --no-pager --lines=3 status logistica-respaldo.service | tail -n 3
else
  echo "  AVISO: no hay /etc/logistica/respaldo.conf; se sigue SIN respaldo previo." >&2
  read -r -p "  ¿Seguir de todos modos? (escriba SI): " r
  [[ "$r" == "SI" ]] || exit 1
fi

echo "2/5 Código ($destino)"
git fetch --prune origin
git checkout --quiet "$destino"
# En una rama (no en un tag o commit suelto) se trae lo último.
[[ "$(git rev-parse --abbrev-ref HEAD)" == HEAD ]] || git pull --ff-only --quiet
nueva="$(git rev-parse --short HEAD)"
echo "  $anterior → $nueva"

echo "3/5 Imágenes logistica-*:$nueva"
sed -i "s/^VERSION=.*/VERSION=$nueva/" "$ENV_FILE"
if ! "${compose[@]}" --profile herramientas build; then
  sed -i "s/^VERSION=.*/VERSION=$anterior/" "$ENV_FILE"
  echo "Falló la construcción: se deja VERSION=$anterior y no se cambió nada en marcha." >&2
  exit 1
fi

echo "4/5 Migraciones"
bash ./migrar.sh

echo "5/5 Arranque"
"${compose[@]}" up -d --wait --remove-orphans
"${compose[@]}" ps
echo
echo "Actualizado a $nueva. Si algo falla: docs/despliegue.md, \"Volver atrás\" (VERSION=$anterior)."
