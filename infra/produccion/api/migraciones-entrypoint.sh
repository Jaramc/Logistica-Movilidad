#!/usr/bin/env bash
# Aplica las migraciones de EF Core con el bundle, conectando como logistica_owner (dueño del esquema).
# La API nunca migra: corre como logistica_app con BaseDatos:AplicarMigraciones=false.
# Argumentos extra se pasan al bundle (por ejemplo: --verbose, o el nombre de una migración para volver a ella).
set -euo pipefail

archivo=/run/secrets/db_owner_password
if [[ ! -r "$archivo" ]]; then
  echo "Falta el secreto db_owner_password." >&2
  exit 1
fi
password="$(<"$archivo")"
password="${password%$'\n'}"

exec ./efbundle --connection "Host=${BD_HOST:-postgres};Port=${BD_PUERTO:-5432};Database=${POSTGRES_DB:?Falta POSTGRES_DB};Username=logistica_owner;Password=${password};GSS Encryption Mode=Disable" "$@"
