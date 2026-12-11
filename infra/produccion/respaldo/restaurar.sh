#!/usr/bin/env bash
# Restaura un respaldo de respaldo.sh: base de datos, almacén de soportes y llaves de Data Protection.
# REEMPLAZA lo que haya. Paso a paso en docs/despliegue.md ("Restaurar un respaldo").
#
#   restaurar.sh <logistica-AAAA-MM-DD_HHMMSS.tar.age> --identidad <llave-privada-age.txt> [--si]
#
# - La llave privada se trae solo para esto (por ejemplo en una memoria USB) y se borra después.
# - Verifica los SHA-256 del respaldo antes de tocar nada.
# - Detiene Caddy y la API, recrea la base (pg_restore --create, como el superusuario), vacía y llena los
#   volúmenes, vuelve a fijar los permisos de logistica_app y levanta todo.
# - Los roles de PostgreSQL no van en el respaldo: en un servidor nuevo los crea la primera inicialización
#   de la base (postgres/10-roles.sh) con los secretos de ESE servidor.
set -euo pipefail

uso() { echo "Uso: $0 <respaldo.tar.age> --identidad <llave-privada.txt> [--si]" >&2; exit 2; }

ARCHIVO=""
IDENTIDAD=""
SI=0
while (( $# )); do
  case "$1" in
    --identidad) IDENTIDAD="${2:-}"; shift 2 ;;
    --si) SI=1; shift ;;
    -h|--help) uso ;;
    *) [[ -z "$ARCHIVO" ]] || uso; ARCHIVO="$1"; shift ;;
  esac
done
[[ -n "$ARCHIVO" && -n "$IDENTIDAD" ]] || uso
[[ -r "$ARCHIVO" ]] || { echo "No se puede leer $ARCHIVO." >&2; exit 1; }
[[ -r "$IDENTIDAD" ]] || { echo "No se puede leer la llave $IDENTIDAD." >&2; exit 1; }
command -v age >/dev/null || { echo "Falta age (apt install age)." >&2; exit 1; }

COMPOSE_DIR="${COMPOSE_DIR:-$(cd "$(dirname "$0")/.." && pwd)}"
POSTGRES_DB="${POSTGRES_DB:-logistica_db}"
VOLUMEN_ALMACEN="${VOLUMEN_ALMACEN:-logistica_almacen}"
VOLUMEN_DP="${VOLUMEN_DP:-logistica_dp_claves}"
IMAGEN_TAR="${IMAGEN_TAR:-postgres:16-alpine}"
ENV_FILE="${LOGISTICA_ENV_FILE:-$COMPOSE_DIR/.env}"
compose=(docker compose -f "$COMPOSE_DIR/docker-compose.prod.yml")
[[ -f "$ENV_FILE" ]] && compose+=(--env-file "$ENV_FILE")

log() { printf '%s %s\n' "$(date '+%H:%M:%S')" "$*"; }

umask 077
TMP="$(mktemp -d "${TMPDIR:-/var/tmp}/logistica-restaurar.XXXXXX")"
trap 'rm -rf "$TMP"' EXIT

log "1/6 Descifrando y verificando $ARCHIVO"
age -d -i "$IDENTIDAD" "$ARCHIVO" | tar -C "$TMP" -xf -
(cd "$TMP" && sha256sum --quiet -c SHA256SUMS)
sed 's/^/  /' "$TMP/INFO"

if (( ! SI )); then
  echo
  echo "Esto BORRA la base $POSTGRES_DB, el almacén y las llaves de Data Protection actuales y pone las del respaldo."
  read -r -p "Escriba RESTAURAR para seguir: " respuesta
  [[ "$respuesta" == "RESTAURAR" ]] || { echo "Cancelado."; exit 1; }
fi

log "2/6 Deteniendo Caddy y la API"
"${compose[@]}" stop caddy api

log "3/6 Base de datos"
"${compose[@]}" up -d --wait postgres
"${compose[@]}" exec -T postgres dropdb -U postgres --if-exists --force "$POSTGRES_DB"
# --create recrea la base con su dueño, permisos y parámetros, tal como estaban.
"${compose[@]}" exec -T postgres pg_restore -U postgres --create --exit-on-error -d postgres <"$TMP/bd.dump"

log "4/6 Almacén y llaves de Data Protection"
# Que Compose cree los volúmenes (si es un servidor nuevo) antes de llenarlos.
"${compose[@]}" create api caddy >/dev/null 2>&1
llenar_volumen() { # llenar_volumen <volumen> <archivo.tar>
  docker run --rm -i --network none -v "$1:/datos" --entrypoint sh "$IMAGEN_TAR" \
    -c 'find /datos -mindepth 1 -delete && tar -C /datos -xpf - && chown -R 1654:1654 /datos && chmod 700 /datos' <"$2"
}
llenar_volumen "$VOLUMEN_ALMACEN" "$TMP/almacen.tar"
llenar_volumen "$VOLUMEN_DP" "$TMP/dp-claves.tar"

log "5/6 Permisos mínimos de logistica_app"
"${compose[@]}" exec -T postgres bash /docker-entrypoint-initdb.d/10-roles.sh >/dev/null

log "6/6 Levantando la API y Caddy"
"${compose[@]}" up -d --wait api caddy

log "Restauración terminada. Verifique con la lista de docs/despliegue.md (login + 2FA y un expediente)."
