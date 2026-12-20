#!/usr/bin/env bash
# Pone (o reemplaza) un secreto sin que quede en el historial de la terminal ni en la pantalla.
#
#   sudo infra/produccion/poner-secreto.sh azure_api_key            # pide el valor sin mostrarlo
#   sudo infra/produccion/poner-secreto.sh sharepoint.pfx ~/app.pfx # copia un archivo (el certificado)
#   sudo infra/produccion/poner-secreto.sh admin_inicial_password --generar  # una al azar, que se muestra UNA vez
#   sudo infra/produccion/poner-secreto.sh admin_inicial_password --vaciar
#
# Después reinicie el servicio que lo usa: docker compose -f docker-compose.prod.yml up -d api
set -euo pipefail

DIR="${SECRETOS_DIR:-/etc/logistica/secretos}"
NOMBRES="postgres_password db_owner_password db_app_password azure_api_key sharepoint.pfx sharepoint_pfx_password admin_inicial_password claude_api_key gemini_api_key"

nombre="${1:-}"
if [[ -z "$nombre" || " $NOMBRES " != *" $nombre "* ]]; then
  echo "Uso: $0 <nombre> [archivo|--vaciar|--generar]" >&2
  echo "Nombres: $NOMBRES" >&2
  echo "--generar es solo para admin_inicial_password." >&2
  exit 2
fi
if [[ "${2:-}" == "--generar" && "$nombre" != admin_inicial_password ]]; then
  echo "--generar es solo para admin_inicial_password: los demás secretos los da otro sistema (o crear-secretos.sh)." >&2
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

# 20 caracteres al azar que siempre pasan PasswordProhibidaValidator: sin vocales, "l" ni "y" no se puede formar
# ninguna palabra común ni de la empresa, y se exigen al menos 10 letras (el validador pide 6 sin contar números).
# Tampoco lleva caracteres que se confundan al copiarla (0/O, 1/I/l) ni símbolos.
generar_password() {
  local clave letras
  while :; do
    clave="$(head -c 1024 /dev/urandom | LC_ALL=C tr -dc 'BCDFGHJKMNPQRSTVWXZbcdfghjkmnpqrstvwxz256789')"
    clave="${clave:0:20}"
    letras="${clave//[0-9]/}"
    if (( ${#clave} == 20 && ${#letras} >= 10 )) && [[ "$clave" == *[0-9]* && "$clave" == *[[:lower:]]* && "$clave" == *[[:upper:]]* ]]; then
      printf '%s' "$clave"
      return 0
    fi
  done
}

destino="$DIR/$nombre"
temporal="$(mktemp "$DIR/.nuevo.XXXXXX")"
trap 'rm -f "$temporal"' EXIT

if [[ "${2:-}" == "--vaciar" ]]; then
  : >"$temporal"
elif [[ "${2:-}" == "--generar" ]]; then
  generar_password >"$temporal"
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
if [[ "${2:-}" == "--generar" ]]; then
  echo
  echo "Contraseña temporal del primer administrador (dura 24 horas y sirve una sola vez):"
  echo
  echo "    $(cat "$destino")"
  echo
  echo "CÓPIELA AHORA en el gestor de contraseñas: no se vuelve a mostrar. Si la pierde, genere otra con --generar."
  echo
fi
echo "Aplíquelo recreando el contenedor: docker compose -f docker-compose.prod.yml up -d --force-recreate api"
