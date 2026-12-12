#!/usr/bin/env bash
# Pruebas de infra/produccion/verificar-env.sh, sin Docker ni red: qué marca como FALTA, que no imprime valores y que
# migrar.sh y actualizar.sh se detienen antes de tocar nada (docker, git y sudo son falsos que anotan si los llaman).
#
#   infra/produccion/pruebas/verificar-env.sh
set -euo pipefail

PRODUCCION="$(cd "$(dirname "$0")/.." && pwd)"
TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT
fallas=0

comprobar() { # comprobar <descripción> <obtenido> <esperado>
  if [[ "$2" == "$3" ]]; then
    printf '  OK %s\n' "$1"
  else
    printf '  FALLA %s\n      obtenido: %s\n      esperado: %s\n' "$1" "$2" "$3" >&2
    fallas=$((fallas + 1))
  fi
}
env_bueno() {
  cat <<'EOF'
DOMINIO=logistica.empresa-de-prueba.test
ACME_EMAIL=ti@empresa-de-prueba.test
VERSION=abc1234
AZURE_ENDPOINT=https://recurso-de-prueba.cognitiveservices.azure.com/
AZURE_MODEL_ID=planillas-gastos-v1
EMPRESA_NIT=900123456
ADMIN_INICIAL_EMAIL=admin@empresa-de-prueba.test
SHAREPOINT_HABILITADO=false
EOF
}
# caso <descripción> <variables que deben faltar, separadas por espacio>: revisa $TMP/env
caso() {
  local codigo=0 esperado=0
  [[ -z "$2" ]] || esperado=1
  bash "$PRODUCCION/verificar-env.sh" "$TMP/env" >"$TMP/salida" 2>&1 || codigo=$?
  comprobar "$1: FALTA" "$(sed -n 's/^  FALTA  //p' "$TMP/salida" | paste -sd' ' -)" "$2"
  comprobar "$1: código de salida" "$codigo" "$esperado"
}
con() { # con <VAR=valor>...: el .env bueno con esas líneas al final (gana la última, como en docker compose)
  { env_bueno; printf '%s\n' "$@"; } >"$TMP/env"
}

echo "== Qué marca como FALTA"
cp "$PRODUCCION/.env.example" "$TMP/env"
caso ".env.example sin tocar" "DOMINIO ACME_EMAIL VERSION AZURE_ENDPOINT EMPRESA_NIT ADMIN_INICIAL_EMAIL"
con; caso "todo lleno" ""
comprobar "todo lleno: las 7 en ok" "$(grep -c '^  ok ' "$TMP/salida")" "7"
con 'VERSION=local'; caso "VERSION=local" "VERSION"
con 'EMPRESA_NIT='; caso "vacía" "EMPRESA_NIT"
con 'EMPRESA_NIT=   # pendiente'; caso "solo un comentario" "EMPRESA_NIT"
con 'EMPRESA_NIT=""'; caso "comillas vacías" "EMPRESA_NIT"
con 'DOMINIO="logistica.ejemplo.invalid"'; caso "*.invalid entre comillas" "DOMINIO"
con 'AZURE_ENDPOINT=https://otro.invalid/'; caso "URL *.invalid" "AZURE_ENDPOINT"
con 'AZURE_ENDPOINT=https://<tu-recurso>.cognitiveservices.azure.com/'; caso "<...> dentro de la URL" "AZURE_ENDPOINT"
con 'DOMINIO=local.empresa-de-prueba.test' 'VERSION=v1.0 # la primera'; caso "valores parecidos a los de ejemplo" ""
env_bueno | grep -v '^EMPRESA_NIT' >"$TMP/env"; caso "la variable no está" "EMPRESA_NIT"
env_bueno | sed 's/$/\r/; s/^VERSION=.*/VERSION=local\r/' >"$TMP/env"; caso "guardado en Windows (CRLF)" "VERSION"
con 'SHAREPOINT_HABILITADO=true' 'SHAREPOINT_TENANT_ID=<tu-tenant-id>' 'SHAREPOINT_CLIENT_ID=id-de-prueba' \
  'SHAREPOINT_SITIO_ID=contoso.sharepoint.com,0,0' 'SHAREPOINT_SITIO_URL=https://empresa-de-prueba.sharepoint.com/sites/Viajes' \
  'SHAREPOINT_LISTA_PLACAS=1' 'SHAREPOINT_LISTA_VIAJES=2' 'SHAREPOINT_LISTA_SOPORTES=3' 'SHAREPOINT_LISTA_PERFILES=4'
caso "SharePoint habilitado a medias" "SHAREPOINT_TENANT_ID SHAREPOINT_SITIO_ID SHAREPOINT_LISTA_REPORTES"
rm "$TMP/env"
codigo=0; bash "$PRODUCCION/verificar-env.sh" "$TMP/env" >/dev/null 2>&1 || codigo=$?
comprobar "sin archivo .env: código de salida" "$codigo" "1"

echo "== No imprime valores ni ejecuta el archivo"
# shellcheck disable=SC2016 # literal a propósito: no debe ejecutarse
con 'EMPRESA_NIT=valor-marcado-1' 'VERSION=<valor-marcado-2>' 'OTRA=$(touch '"$TMP"'/ejecutado)'
bash "$PRODUCCION/verificar-env.sh" "$TMP/env" >"$TMP/salida" 2>&1 || true
comprobar "ningún valor en la salida" "$(grep -cE 'valor-marcado|empresa-de-prueba|abc1234' "$TMP/salida" || true)" "0"
comprobar "el archivo no se ejecuta" "$([[ -e "$TMP/ejecutado" ]] && echo si || echo no)" "no"

echo "== migrar.sh y actualizar.sh se detienen"
mkdir "$TMP/bin"
for orden in docker git sudo; do
  printf '#!/usr/bin/env bash\necho "%s $*" >>"%s/llamadas"\n' "$orden" "$TMP" >"$TMP/bin/$orden"
  chmod 755 "$TMP/bin/$orden"
done
for script in migrar.sh actualizar.sh; do
  con 'VERSION=local'
  : >"$TMP/llamadas"
  codigo=0
  PATH="$TMP/bin:$PATH" LOGISTICA_ENV_FILE="$TMP/env" bash "$PRODUCCION/$script" >"$TMP/salida" 2>&1 </dev/null || codigo=$?
  comprobar "$script con VERSION=local: código de salida" "$codigo" "1"
  comprobar "$script con VERSION=local: dice qué falta" "$(grep -c '^  FALTA  VERSION$' "$TMP/salida")" "1"
  comprobar "$script con VERSION=local: no llamó a docker, git ni sudo" "$(cat "$TMP/llamadas")" ""
done
con; : >"$TMP/llamadas"
PATH="$TMP/bin:$PATH" LOGISTICA_ENV_FILE="$TMP/env" bash "$PRODUCCION/migrar.sh" >/dev/null 2>&1
comprobar "migrar.sh con todo lleno: sigue con docker" "$(grep -c '^docker ' "$TMP/llamadas")" "2"

echo
if (( fallas )); then
  echo "verificar-env: $fallas falla(s)." >&2
  exit 1
fi
echo "verificar-env: todo bien."
