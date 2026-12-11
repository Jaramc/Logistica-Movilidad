#!/usr/bin/env bash
# Respaldo diario de Logística & Movilidad (lo corre el timer de systemd logistica-respaldo.timer, como root).
#
#   1. pg_dump de la base en formato custom (-Fc).
#   2. tar del almacén de soportes (volumen logistica_almacen) y de las llaves de Data Protection
#      (logistica_dp_claves). Sin esas llaves nadie puede entrar después de restaurar (SECURITY.md §3).
#   3. Todo en un solo .tar con SHA256SUMS, cifrado con age para las llaves PÚBLICAS de
#      AGE_DESTINATARIOS. La llave privada no vive en el servidor: el respaldo no se puede leer desde aquí.
#   4. Guarda 7 locales y sube una copia con rclone: 30 diarias y 12 mensuales en el destino remoto.
#
# Son datos personales de conductores: nada sale del servidor sin cifrar y no se escribe nada sin cifrar
# fuera de una carpeta temporal 700 que se borra al terminar.
#
# Configuración: /etc/logistica/respaldo.conf (ver respaldo.conf.example), o RESPALDO_CONF=<ruta>.
set -euo pipefail

CONF="${RESPALDO_CONF:-/etc/logistica/respaldo.conf}"
if [[ ! -r "$CONF" ]]; then
  echo "No se puede leer la configuración $CONF (copie respaldo.conf.example)." >&2
  exit 1
fi
# shellcheck source=/dev/null
source "$CONF"

: "${COMPOSE_DIR:?Falta COMPOSE_DIR en $CONF}"
: "${LOCAL_DIR:?Falta LOCAL_DIR en $CONF}"
: "${AGE_DESTINATARIOS:?Falta AGE_DESTINATARIOS en $CONF}"
RETENCION_LOCAL="${RETENCION_LOCAL:-7}"
RETENCION_DIARIAS="${RETENCION_DIARIAS:-30}"
RETENCION_MENSUALES="${RETENCION_MENSUALES:-12}"
RCLONE_DESTINO="${RCLONE_DESTINO:-}"
POSTGRES_DB="${POSTGRES_DB:-logistica_db}"
VOLUMEN_ALMACEN="${VOLUMEN_ALMACEN:-logistica_almacen}"
VOLUMEN_DP="${VOLUMEN_DP:-logistica_dp_claves}"
# Imagen que ya está en el servidor y trae tar: no se descarga nada para respaldar.
IMAGEN_TAR="${IMAGEN_TAR:-postgres:16-alpine}"

log() { printf '%s %s\n' "$(date '+%Y-%m-%dT%H:%M:%S%z')" "$*"; }

if [[ ! -s "$AGE_DESTINATARIOS" ]] || ! grep -q '^age1' "$AGE_DESTINATARIOS"; then
  echo "AGE_DESTINATARIOS ($AGE_DESTINATARIOS) no tiene ninguna llave pública age1…" >&2
  exit 1
fi
command -v age >/dev/null || { echo "Falta age (apt install age)." >&2; exit 1; }
if [[ -n "$RCLONE_DESTINO" ]]; then
  command -v rclone >/dev/null || { echo "Falta rclone." >&2; exit 1; }
fi

# Un solo respaldo a la vez.
mkdir -p "$LOCAL_DIR"
chmod 700 "$LOCAL_DIR"
exec 9>"$LOCAL_DIR/.bloqueo"
flock -n 9 || { echo "Ya hay un respaldo en curso." >&2; exit 1; }

umask 077
TMP="$(mktemp -d "${TMPDIR:-/var/tmp}/logistica-respaldo.XXXXXX")"
trap 'rm -rf "$TMP"' EXIT

ENV_FILE="${LOGISTICA_ENV_FILE:-$COMPOSE_DIR/.env}"
compose=(docker compose -f "$COMPOSE_DIR/docker-compose.prod.yml")
[[ -f "$ENV_FILE" ]] && compose+=(--env-file "$ENV_FILE")

FECHA="$(date '+%Y-%m-%d_%H%M%S')"
NOMBRE="logistica-${FECHA}.tar.age"
mkdir "$TMP/respaldo"

log "1/4 pg_dump de $POSTGRES_DB"
"${compose[@]}" exec -T postgres pg_dump -U postgres -d "$POSTGRES_DB" -Fc --no-password >"$TMP/respaldo/bd.dump"
# Que el volcado se pueda leer (falla si quedó truncado).
"${compose[@]}" exec -T postgres pg_restore --list <"$TMP/respaldo/bd.dump" >/dev/null

log "2/4 Almacén y llaves de Data Protection"
volcar_volumen() { # volcar_volumen <volumen> <archivo>
  docker run --rm --network none -v "$1:/datos:ro" --entrypoint tar "$IMAGEN_TAR" -C /datos -cf - . >"$2"
}
volcar_volumen "$VOLUMEN_ALMACEN" "$TMP/respaldo/almacen.tar"
volcar_volumen "$VOLUMEN_DP" "$TMP/respaldo/dp-claves.tar"

{
  echo "fecha=$FECHA"
  echo "base=$POSTGRES_DB"
  echo "version_imagen=$(docker inspect --format '{{.Config.Image}}' "$("${compose[@]}" ps -q api 2>/dev/null | head -n1)" 2>/dev/null || echo desconocida)"
  echo "commit=$(git -C "$COMPOSE_DIR" rev-parse --short HEAD 2>/dev/null || echo desconocido)"
} >"$TMP/respaldo/INFO"
(cd "$TMP/respaldo" && sha256sum bd.dump almacen.tar dp-claves.tar INFO >SHA256SUMS)

log "3/4 Cifrado con age"
tar -C "$TMP/respaldo" -cf - . | age -R "$AGE_DESTINATARIOS" -o "$LOCAL_DIR/$NOMBRE.parcial"
mv "$LOCAL_DIR/$NOMBRE.parcial" "$LOCAL_DIR/$NOMBRE"
rm -rf "$TMP/respaldo"
log "  $LOCAL_DIR/$NOMBRE ($(du -h "$LOCAL_DIR/$NOMBRE" | cut -f1))"

# Retención local: los N más recientes (los nombres llevan la fecha, el orden alfabético es el cronológico).
mapfile -t locales < <(find "$LOCAL_DIR" -maxdepth 1 -name 'logistica-*.tar.age' -printf '%f\n' | sort)
if (( ${#locales[@]} > RETENCION_LOCAL )); then
  for viejo in "${locales[@]:0:${#locales[@]}-RETENCION_LOCAL}"; do
    rm -f "$LOCAL_DIR/$viejo"
    log "  borrado local: $viejo"
  done
fi

if [[ -z "$RCLONE_DESTINO" ]]; then
  log "4/4 Sin RCLONE_DESTINO: el respaldo queda solo en este servidor."
  exit 0
fi

log "4/4 Copia remota en $RCLONE_DESTINO"
rclone copyto "$LOCAL_DIR/$NOMBRE" "$RCLONE_DESTINO/diarias/$NOMBRE"

# Mensual: el primer respaldo de cada mes que llegue bien (si el día 1 falla, sirve el del día 2).
MES="${FECHA:0:7}"
if ! grep -q "^logistica-${MES}" <<<"$(rclone lsf --files-only "$RCLONE_DESTINO/mensuales" 2>/dev/null || true)"; then
  rclone copyto "$LOCAL_DIR/$NOMBRE" "$RCLONE_DESTINO/mensuales/$NOMBRE"
  log "  copia mensual de $MES"
fi

podar_remoto() { # podar_remoto <carpeta> <cuántos conservar>
  local carpeta="$1" conservar="$2" archivos
  mapfile -t archivos < <(rclone lsf --files-only "$RCLONE_DESTINO/$carpeta" | grep '^logistica-.*\.tar\.age$' | sort)
  if (( ${#archivos[@]} > conservar )); then
    for viejo in "${archivos[@]:0:${#archivos[@]}-conservar}"; do
      rclone deletefile "$RCLONE_DESTINO/$carpeta/$viejo"
      log "  borrado remoto: $carpeta/$viejo"
    done
  fi
}
podar_remoto diarias "$RETENCION_DIARIAS"
podar_remoto mensuales "$RETENCION_MENSUALES"

log "Respaldo terminado: $NOMBRE"
