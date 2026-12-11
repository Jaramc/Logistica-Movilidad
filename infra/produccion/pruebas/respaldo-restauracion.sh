#!/usr/bin/env bash
# Ciclo completo de respaldo y restauración, en local, con el stack de levantar.sh y el viaje de
# sembrar-viaje.sh:
#   1. Respaldo con respaldo/respaldo.sh (cifrado con age; destino "remoto" = una carpeta local con rclone).
#      Se corre 4 veces con retenciones pequeñas para probar la poda local, diaria y mensual.
#   2. Se anotan filas de las tablas clave y el SHA-256 de 3 archivos del almacén (2 fotos y el expediente).
#   3. Se BORRA todo (docker compose down -v) y se restaura el último respaldo en una base vacía.
#   4. La API arranca, las filas y los hashes son iguales, el login con 2FA funciona (las llaves de Data
#      Protection volvieron) y el expediente se descarga y verifica igual.
set -euo pipefail
# shellcheck source=comun.sh
source "$(dirname "$0")/comun.sh"

VIAJE=1001
TABLAS=(usuarios conductores vehiculos viajes planillas_viaje traslados soportes soporte_archivos expedientes_viaje auditoria)

preparar_herramientas
RESPALDOS="$PRUEBA_DIR/respaldos"
REMOTO="$PRUEBA_DIR/remoto"
rm -rf "$RESPALDOS" "$REMOTO"
mkdir -p "$PRUEBA_DIR/age"

paso "Llaves age de prueba (la privada solo existe en PRUEBA_DIR)"
if [[ ! -s "$PRUEBA_DIR/age/clave-privada.txt" ]]; then
  age-keygen -o "$PRUEBA_DIR/age/clave-privada.txt" 2>/dev/null
fi
grep -o 'age1[0-9a-z]*' "$PRUEBA_DIR/age/clave-privada.txt" >"$PRUEBA_DIR/age/destinatarios.txt"
ok "destinatario $(cut -c1-20 "$PRUEBA_DIR/age/destinatarios.txt")…"

cat >"$PRUEBA_DIR/respaldo.conf" <<EOF
COMPOSE_DIR=$PRODUCCION
LOCAL_DIR=$RESPALDOS
AGE_DESTINATARIOS=$PRUEBA_DIR/age/destinatarios.txt
RCLONE_DESTINO=$REMOTO
RETENCION_LOCAL=2
RETENCION_DIARIAS=3
RETENCION_MENSUALES=12
POSTGRES_DB=logistica_db
EOF

estado_actual() { # filas por tabla + hashes de 3 archivos del almacén + número de llaves de Data Protection
  for t in "${TABLAS[@]}"; do
    printf '%s=%s\n' "$t" "$(psql_bd -c "SELECT count(*) FROM $t")"
  done
  local rutas
  rutas="$(psql_bd -c "SELECT ruta_almacen FROM soporte_archivos ORDER BY id LIMIT 2") $(psql_bd -c "SELECT ruta_pdf FROM expedientes_viaje WHERE viaje_id = $VIAJE ORDER BY numero LIMIT 1")"
  # shellcheck disable=SC2086
  docker run --rm --network none -v logistica_almacen:/datos:ro --entrypoint sh postgres:16-alpine -c \
    'cd /datos && for r in "$@"; do sha256sum "$r"; done' sh $rutas
  printf 'llaves_dp=%s\n' "$(docker run --rm --network none -v logistica_dp_claves:/d:ro --entrypoint sh postgres:16-alpine -c 'ls /d/*.xml | wc -l')"
}

paso "Estado antes del respaldo"
[[ "$(psql_bd -c "SELECT count(*) FROM expedientes_viaje WHERE viaje_id = $VIAJE")" -ge 1 ]] \
  || falla "falta el viaje con expediente: corra antes pruebas/sembrar-viaje.sh"
# Primero el expediente: su login deja filas en auditoria, y la foto se toma después.
expediente_antes="$(cliente expediente --viaje "$VIAJE" | grep -o 'sha256=[0-9a-f]*')"
ok "expediente: $expediente_antes"
estado_actual >"$PRUEBA_DIR/estado-antes.txt"
sed 's/^/  /' "$PRUEBA_DIR/estado-antes.txt"

paso "Respaldo (4 corridas para probar la retención: 2 locales, 3 diarias, 1 mensual)"
for i in 1 2 3 4; do
  RESPALDO_CONF="$PRUEBA_DIR/respaldo.conf" bash "$PRODUCCION/respaldo/respaldo.sh" >"$PRUEBA_DIR/respaldo-$i.log" 2>&1 \
    || { cat "$PRUEBA_DIR/respaldo-$i.log" >&2; falla "respaldo $i"; }
  sleep 1 # los nombres llevan la hora con segundos
done
tail -n 4 "$PRUEBA_DIR/respaldo-4.log" | sed 's/^/  /'
locales=$(find "$RESPALDOS" -name 'logistica-*.tar.age' | wc -l)
diarias=$(find "$REMOTO/diarias" -name 'logistica-*.tar.age' | wc -l)
mensuales=$(find "$REMOTO/mensuales" -name 'logistica-*.tar.age' | wc -l)
[[ "$locales/$diarias/$mensuales" == "2/3/1" ]] || falla "retención: locales/diarias/mensuales = $locales/$diarias/$mensuales (se esperaba 2/3/1)"
ok "retención: 2 locales, 3 diarias y 1 mensual"
ULTIMO="$(find "$RESPALDOS" -name 'logistica-*.tar.age' | sort | tail -n1)"
cmp -s "$ULTIMO" "$REMOTO/diarias/$(basename "$ULTIMO")" || falla "la copia remota no es idéntica a la local"
ok "la copia remota es idéntica a la local"

paso "El respaldo está cifrado"
[[ "$(head -c 21 "$ULTIMO")" == "age-encryption.org/v1" ]] || falla "no empieza con el encabezado de age"
for texto in PRUEBA01 ZZZ999 '%PDF' 'PGDMP' '<key id=' 'Conductor de Prueba'; do
  if grep -aqF "$texto" "$ULTIMO"; then falla "el archivo cifrado contiene «$texto» en claro"; fi
done
ok "sin texto en claro (placas, conductor, PDF, volcado ni llaves)"
if age -d -i /dev/null "$ULTIMO" >/dev/null 2>&1; then falla "se pudo descifrar sin la llave"; fi
ok "no se descifra sin la llave privada"
if [[ -n "$(find "$PRUEBA_DIR/tmp" -mindepth 1 -maxdepth 1 -name 'logistica-respaldo.*')" ]]; then falla "quedó una carpeta temporal sin cifrar"; fi
ok "no quedan temporales sin cifrar"

paso "Se borra TODO (volúmenes incluidos)"
"${COMPOSE[@]}" down -v >/dev/null 2>&1
for v in logistica_postgres_datos logistica_almacen logistica_dp_claves; do
  docker volume inspect "$v" >/dev/null 2>&1 && falla "el volumen $v sigue existiendo"
done
ok "sin volúmenes de datos"

paso "Restauración en una base vacía"
RESTAURAR_INICIO=$SECONDS
bash "$PRODUCCION/respaldo/restaurar.sh" "$ULTIMO" --identidad "$PRUEBA_DIR/age/clave-privada.txt" --si 2>&1 \
  | grep -v 'Container\|Network\|Volume' | sed 's/^/  /'
ok "restaurado en $(( SECONDS - RESTAURAR_INICIO )) s"

paso "Comparación"
estado_actual >"$PRUEBA_DIR/estado-despues.txt"
if diff -u "$PRUEBA_DIR/estado-antes.txt" "$PRUEBA_DIR/estado-despues.txt"; then
  ok "filas de ${#TABLAS[@]} tablas, SHA-256 de 3 archivos del almacén y llaves de Data Protection: iguales"
else
  falla "el estado restaurado no es igual"
fi
permisos="$(psql_bd -c "SELECT string_agg(privilege_type, ',' ORDER BY privilege_type) FROM information_schema.role_table_grants WHERE table_name='auditoria' AND grantee='logistica_app'")"
[[ "$permisos" == "INSERT,SELECT" ]] || falla "logistica_app sobre auditoria tras restaurar: $permisos"
ok "logistica_app sobre auditoria: $permisos"
esperar "Caddy y la API responden" 60 curl -fsSk -o /dev/null "$URL/api/auth/antiforgery"
cliente sesion
expediente_despues="$(cliente expediente --viaje "$VIAJE" | grep -o 'sha256=[0-9a-f]*')"
[[ "$expediente_antes" == "$expediente_despues" ]] || falla "expediente distinto: $expediente_antes / $expediente_despues"
ok "expediente igual y verificado por la API: $expediente_despues"

echo
echo "Respaldo y restauración: todo bien."
