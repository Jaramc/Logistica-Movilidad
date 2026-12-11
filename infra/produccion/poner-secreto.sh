#!/usr/bin/env bash
# Pone (o reemplaza) un secreto sin que quede en el historial de la terminal ni en la pantalla.
#
#   sudo infra/produccion/poner-secreto.sh azure_api_key            # pide el valor sin mostrarlo
#   sudo infra/produccion/poner-secreto.sh sharepoint.pfx ~/app.pfx # copia un archivo (el certificado)
#   sudo infra/produccion/poner-secreto.sh admin_inicial_password --vaciar
#
# Después reinicie el servicio que lo usa: docker compose -f docker-compose.prod.yml up -d api
set -euo pipefail

DIR="${SECRETOS_DIR:-/etc/logistica/secretos}"
NOMBRES="postgres_password db_owner_password db_app_password azure_api_key sharepoint.pfx sharepoint_pfx_password admin_inicial_password"

nombre="${1:-}"
if [[ -z "$nombre" || " $NOMBRES " != *" $nombre "* ]]; then
  echo "Uso: $0 <nombre> [archivo|--vaciar]" >&2
  echo "Nombres: $NOMBRES" >&2
  exit 2
fi
if [[ ! -d "$DIR" ]]; then
  echo "No existe $DIR. Corra primero infra/produccion/crear-secretos.sh." >&2
  exit 1
fi
case "$nombre" in
  postgres_password|db_owner_password|db_app_password)
    echo "Aviso: cambiar este archivo NO cambia la contraseña dentro de PostgreSQL. Siga SECURITY.md §3 (ALTER ROLE)." >&2 ;;
esac

destino="$DIR/$nombre"
temporal="$(mktemp "$DIR/.nuevo.XXXXXX")"
trap 'rm -f "$temporal"' EXIT

if [[ "${2:-}" == "--vaciar" ]]; then
  : >"$temporal"
elif [[ -n "${2:-}" ]]; then
  cp -- "$2" "$temporal"
else
  read -r -s -p "Valor de $nombre (no se muestra): " valor
  echo
  if [[ -z "$valor" ]]; then
    echo "Valor vacío: no se cambió nada (use --vaciar para dejarlo vacío)." >&2
    exit 1
  fi
  printf '%s' "$valor" >"$temporal"
  unset valor
fi

# Se escribe sobre el MISMO archivo (no mv): Docker monta el secreto por su inodo y un contenedor
# creado antes no podría reiniciar si el archivo se reemplaza.
[[ -e "$destino" ]] || install -m 444 /dev/null "$destino"
chmod u+w "$destino"
cat "$temporal" >"$destino"
chmod 444 "$destino"
echo "Listo: $destino"
echo "Aplíquelo recreando el contenedor: docker compose -f docker-compose.prod.yml up -d --force-recreate api"
