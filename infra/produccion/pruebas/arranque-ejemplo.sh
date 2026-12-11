#!/usr/bin/env bash
# La API (imagen de producción) se niega a arrancar en Production con valores de ejemplo o incompletos.
# Corre la imagen logistica-api:local con distintos secretos y variables y exige que el proceso termine
# con error y explique por qué. Los casos con base de datos usan la red del stack de levantar.sh.
set -euo pipefail
# shellcheck source=comun.sh
source "$(dirname "$0")/comun.sh"

IMAGEN="logistica-api:${VERSION:-local}"
EJEMPLO="$PRUEBA_DIR/secretos-ejemplo"
rm -rf "$EJEMPLO"
bash "$PRODUCCION/crear-secretos.sh" --dir "$EJEMPLO" --ejemplo >/dev/null
fallas=0

# arrancar <descripción> <texto esperado en el log> <dir de secretos> [VAR=valor...]
arrancar() {
  local descripcion="$1" esperado="$2" secretos="$3"; shift 3
  # Variables de base, que cada caso puede reemplazar (sin repetir la misma variable dos veces).
  local -A entorno=([ASPNETCORE_ENVIRONMENT]=Production [AllowedHosts]=localhost [POSTGRES_DB]=logistica_db
    [AzureDocumentIntelligence__Endpoint]=https://azure-de-prueba.invalid/ [Empresa__Nit]=999999999)
  for v in "$@"; do entorno[${v%%=*}]="${v#*=}"; done
  local args=(--rm --network logistica_interna --read-only --tmpfs /tmp)
  for k in "${!entorno[@]}"; do args+=(-e "$k=${entorno[$k]}"); done
  for s in db_app_password azure_api_key; do
    if [[ -f "$secretos/$s" ]]; then args+=(-v "$secretos/$s:/run/secrets/$s:ro"); fi
  done
  local salida codigo=0
  local inicio=$SECONDS
  salida="$(timeout 90 docker run "${args[@]}" "$IMAGEN" 2>&1 </dev/null)" || codigo=$?
  echo "    ($(( SECONDS - inicio )) s, código $codigo)"
  if (( codigo == 0 || codigo == 124 )); then
    printf '  \033[31mFALLA\033[0m %s: la API arrancó (código %s)\n' "$descripcion" "$codigo" >&2
    fallas=$((fallas + 1))
  elif ! grep -qF "$esperado" <<<"$salida"; then
    printf '  \033[31mFALLA\033[0m %s: terminó (código %s) pero sin «%s»\n' "$descripcion" "$codigo" "$esperado" >&2
    tail -n 5 <<<"$salida" >&2
    fallas=$((fallas + 1))
  else
    ok "$descripcion → se niega a arrancar (código $codigo): «$esperado»"
  fi
}

paso "Production con valores de ejemplo"
arrancar "contraseña de BD de ejemplo (tu_password)" "contiene un valor de ejemplo" "$EJEMPLO"
arrancar "clave de Azure de ejemplo (<tu-api-key>), resto válido" "credenciales de Azure Document Intelligence o son de ejemplo" \
  "$(mkdir -p "$PRUEBA_DIR/mezcla" && cp -f "$PRUEBA_DIR/secretos/db_app_password" "$PRUEBA_DIR/mezcla/" && cp -f "$EJEMPLO/azure_api_key" "$PRUEBA_DIR/mezcla/" && echo "$PRUEBA_DIR/mezcla")"
arrancar "endpoint de Azure de ejemplo (.env.example)" "credenciales de Azure Document Intelligence o son de ejemplo" "$PRUEBA_DIR/secretos" \
  "AzureDocumentIntelligence__Endpoint=https://<tu-recurso>.cognitiveservices.azure.com/"
arrancar "sin Empresa:Nit" "Nit es obligatorio en Production" "$PRUEBA_DIR/secretos" "Empresa__Nit="
arrancar "sin el secreto db_app_password" "Falta el secreto db_app_password" "$PRUEBA_DIR/vacio-$$"
rm -rf "$PRUEBA_DIR/mezcla" "$EJEMPLO"

echo
if (( fallas )); then
  echo "Arranque con valores de ejemplo: $fallas falla(s)." >&2
  exit 1
fi
echo "Arranque con valores de ejemplo: la API se negó en todos los casos."
