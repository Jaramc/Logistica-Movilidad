#!/usr/bin/env bash
# Aplica las migraciones pendientes como logistica_owner y vuelve a fijar los permisos mínimos de
# logistica_app (auditoria solo SELECT e INSERT). Es el único camino para cambiar el esquema en producción.
#
#   infra/produccion/migrar.sh                # migra a la última versión de la imagen de migraciones
#   infra/produccion/migrar.sh <Migracion>    # vuelve (o avanza) hasta esa migración (ver docs/despliegue.md)
#
# Antes revisa el .env con verificar-env.sh y se detiene si falta algo.
# Usa la imagen logistica-migraciones:$VERSION (de .env). Constrúyala antes con:
#   docker compose -f docker-compose.prod.yml --profile herramientas build migraciones
set -euo pipefail

cd "$(dirname "$0")"
ENV_FILE="${LOGISTICA_ENV_FILE:-.env}"
bash ./verificar-env.sh "$ENV_FILE"
compose=(docker compose -f docker-compose.prod.yml --env-file "$ENV_FILE")

echo "1/2 Migraciones (rol logistica_owner)"
"${compose[@]}" --profile herramientas run --rm migraciones "$@"

echo "2/2 Permisos mínimos de logistica_app (docs/db/01_roles_permisos_minimos.sql)"
"${compose[@]}" exec -T postgres bash /docker-entrypoint-initdb.d/10-roles.sh

echo "Migraciones aplicadas."
