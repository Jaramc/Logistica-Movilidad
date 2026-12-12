#!/usr/bin/env bash
# Levanta en este equipo el mismo stack de producción (docker-compose.prod.yml) con DOMINIO=localhost,
# secretos de prueba al azar y Caddy en https://localhost:8443. Sigue los pasos de docs/despliegue.md:
# base de datos → migraciones → API y Caddy → activar el primer administrador.
#
#   infra/produccion/pruebas/levantar.sh [--sin-compilar]       Apagar: infra/produccion/pruebas/bajar.sh
set -euo pipefail
# shellcheck source=comun.sh
source "$(dirname "$0")/comun.sh"

COMPILAR=1
[[ "${1:-}" == "--sin-compilar" ]] && COMPILAR=0

paso "Entorno de prueba en $PRUEBA_DIR"
preparar_entorno
ok "secretos y .env de prueba"

if (( COMPILAR )); then
  paso "Imágenes"
  "${COMPOSE[@]}" --profile herramientas build
fi

paso "Base de datos (crea los roles con los secretos)"
"${COMPOSE[@]}" up -d --wait postgres
ok "postgres sano"

paso "Migraciones como logistica_owner"
bash "$PRODUCCION/migrar.sh" >/dev/null
ok "$(psql_bd -c 'SELECT count(*) FROM "__EFMigrationsHistory"') migraciones aplicadas"
permisos="$(psql_bd -c "SELECT string_agg(privilege_type, ',' ORDER BY privilege_type) FROM information_schema.role_table_grants WHERE table_name='auditoria' AND grantee='logistica_app'")"
[[ "$permisos" == "INSERT,SELECT" ]] || falla "logistica_app sobre auditoria: $permisos (se esperaba INSERT,SELECT)"
ok "logistica_app sobre auditoria: $permisos"

# Con la base vacía, la contraseña del primer administrador sale de --generar, como en el paso 6 de la guía: si no
# pasara el validador de la API, la activación de abajo fallaría. La salida se descarta: la contraseña no va al log.
if [[ "$(psql_bd -c 'SELECT count(*) FROM usuarios')" == 0 ]]; then
  SECRETOS_DIR="$PRUEBA_DIR/secretos" bash "$PRODUCCION/poner-secreto.sh" admin_inicial_password --generar >/dev/null
  ok "contraseña inicial generada con poner-secreto.sh --generar"
fi

paso "API y Caddy"
"${COMPOSE[@]}" up -d --wait api caddy
esperar "Caddy responde en $URL" 60 curl -fsSk -o /dev/null "$URL/"

paso "Primer administrador (SECURITY.md §2)"
if [[ -s "$PRUEBA_DIR/cuenta-admin.json" ]] && cliente sesion >/dev/null 2>&1; then
  ok "ya estaba activo"
else
  rm -f "$PRUEBA_DIR/cuenta-admin.json"
  cliente activar-admin --email admin@prueba.test --password-temporal "$(cat "$PRUEBA_DIR/secretos/admin_inicial_password")"
fi
# Paso 4 de SECURITY.md §2: quitar la contraseña inicial y reiniciar la API.
if [[ -s "$PRUEBA_DIR/secretos/admin_inicial_password" ]]; then
  SECRETOS_DIR="$PRUEBA_DIR/secretos" bash "$PRODUCCION/poner-secreto.sh" admin_inicial_password --vaciar >/dev/null
  "${COMPOSE[@]}" up -d --wait --force-recreate api
  ok "admin_inicial_password vaciado y API recreada"
fi
echo
echo "Listo: $URL   (apagar con infra/produccion/pruebas/bajar.sh)"
