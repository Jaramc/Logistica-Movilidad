#!/usr/bin/env bash
# Revisa el .env antes de construir o migrar: cada variable obligatoria queda como "ok" o "FALTA". Nunca imprime los
# valores. Termina con código 1 si falta alguna. Lo corren primero migrar.sh y actualizar.sh.
#
#   infra/produccion/verificar-env.sh [archivo]      # por defecto infra/produccion/.env
#
# FALTA = la variable no está, está vacía o sigue con el valor de ejemplo de .env.example ("local", "*.invalid" o
# "<...>"). El compose solo exige que no estén vacías, y con VERSION=local no se puede volver atrás.
# Los SHAREPOINT_* solo se revisan con SHAREPOINT_HABILITADO=true.
set -euo pipefail

ENV_FILE="${1:-${LOGISTICA_ENV_FILE:-$(dirname "$0")/.env}}"
OBLIGATORIAS=(DOMINIO ACME_EMAIL VERSION AZURE_ENDPOINT AZURE_MODEL_ID EMPRESA_NIT ADMIN_INICIAL_EMAIL)
SHAREPOINT=(SHAREPOINT_TENANT_ID SHAREPOINT_CLIENT_ID SHAREPOINT_SITIO_ID SHAREPOINT_SITIO_URL SHAREPOINT_LISTA_PLACAS
  SHAREPOINT_LISTA_VIAJES SHAREPOINT_LISTA_SOPORTES SHAREPOINT_LISTA_PERFILES SHAREPOINT_LISTA_REPORTES)

if [[ ! -r "$ENV_FILE" ]]; then
  echo "No se puede leer $ENV_FILE. Cree el archivo con: cp .env.example .env (docs/despliegue.md, paso 5)." >&2
  exit 1
fi

# Valor de una variable como lo lee docker compose: gana la última línea, sin comillas, comentario final ni \r. El
# archivo no se carga con source: así nada de lo que tenga se ejecuta.
valor() {
  local linea v
  linea="$(grep -E "^[[:space:]]*(export[[:space:]]+)?$1[[:space:]]*=" "$ENV_FILE" | tail -n 1 || true)"
  v="${linea#*=}"
  v="${v%$'\r'}"
  v="${v#"${v%%[![:space:]]*}"}"
  case "$v" in
    \"*) v="${v#\"}"; v="${v%%\"*}" ;;
    \'*) v="${v#\'}"; v="${v%%\'*}" ;;
    \#*) v="" ;;
    *) v="${v%%[[:space:]]#*}"; v="${v%"${v##*[![:space:]]}"}" ;;
  esac
  printf '%s' "$v"
}

de_ejemplo() { # de_ejemplo <valor>: vacío, "local", un dominio *.invalid o algo entre <...>
  local v; v="$(printf %s "$1" | tr "[:upper:]" "[:lower:]")"
  [[ -z "$v" || "$v" == local || "$v" == *"<"*">"* || "$v" =~ \.invalid([:/]|$) ]]
}

faltan=0
revisar() { # revisar <variable> [texto de ejemplo adicional]
  local v
  v="$(valor "$1")"
  if de_ejemplo "$v" || [[ -n "${2:-}" && "$v" == *"$2"* ]]; then
    printf '  FALTA  %s\n' "$1"
    faltan=$((faltan + 1))
  else
    printf '  ok     %s\n' "$1"
  fi
}

echo "Variables obligatorias de $ENV_FILE (no se muestran los valores):"
for nombre in "${OBLIGATORIAS[@]}"; do revisar "$nombre"; done
habilitado="$(valor SHAREPOINT_HABILITADO)"
if [[ "$(printf %s "$habilitado" | tr "[:upper:]" "[:lower:]")" == true ]]; then
  for nombre in "${SHAREPOINT[@]}"; do revisar "$nombre" contoso; done
fi

if (( faltan )); then
  echo "Faltan $faltan: están vacías o con el valor de ejemplo. Corríjalas con nano .env (docs/despliegue.md, paso 5)." >&2
  exit 1
fi
