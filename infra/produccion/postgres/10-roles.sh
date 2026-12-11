#!/usr/bin/env bash
# Crea (o revisa) los roles logistica_owner y logistica_app con docs/db/01_roles_permisos_minimos.sql.
# Las contraseñas salen de los secretos montados en /run/secrets, nunca de un archivo del repositorio.
#
# - La imagen de PostgreSQL lo corre sola la primera vez (base vacía), desde /docker-entrypoint-initdb.d.
# - Es idempotente: infra/produccion/migrar.sh lo vuelve a correr después de cada migración, para que la
#   tabla auditoria quede sin UPDATE/DELETE/TRUNCATE para la app.
#   docker compose exec -T postgres bash /docker-entrypoint-initdb.d/10-roles.sh
set -euo pipefail

leer() {
  local archivo="/run/secrets/$1" valor
  if [[ ! -r "$archivo" ]]; then
    echo "Falta el secreto $1." >&2
    exit 1
  fi
  valor="$(<"$archivo")"
  printf '%s' "${valor%$'\n'}"
}

owner_password="$(leer db_owner_password)"
app_password="$(leer db_app_password)"
if [[ -z "$owner_password" || -z "$app_password" ]]; then
  echo "db_owner_password y db_app_password no pueden estar vacíos." >&2
  exit 1
fi

# Por el socket local, como el superusuario de la imagen. Las contraseñas van como variables de psql.
psql -v ON_ERROR_STOP=1 --no-psqlrc --quiet \
  --username "${POSTGRES_USER:-postgres}" --dbname "${POSTGRES_DB:?Falta POSTGRES_DB}" \
  -v owner_password="$owner_password" -v app_password="$app_password" \
  -f /opt/logistica/01_roles_permisos_minimos.sql
