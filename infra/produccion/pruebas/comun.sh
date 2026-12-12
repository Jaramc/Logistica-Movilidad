#!/usr/bin/env bash
# Funciones y variables comunes de las pruebas locales del despliegue (se carga con source).
# Todo lo que generan (secretos de prueba, .env, respaldos, llaves age) vive en PRUEBA_DIR, fuera del
# repositorio. Nunca se usan valores reales.
set -euo pipefail

PRUEBAS="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PRODUCCION="$(cd "$PRUEBAS/.." && pwd)"
# shellcheck disable=SC2034 # la usan los scripts que cargan este archivo
RAIZ="$(cd "$PRODUCCION/../.." && pwd)"
PRUEBA_DIR="${PRUEBA_DIR:-$HOME/.logistica-prueba}"
PUERTO_HTTP="${PUERTO_HTTP:-8088}"
PUERTO_HTTPS="${PUERTO_HTTPS:-8443}"
URL="https://localhost:${PUERTO_HTTPS}"
export LOGISTICA_ENV_FILE="$PRUEBA_DIR/env.prueba"
COMPOSE=(docker compose -f "$PRODUCCION/docker-compose.prod.yml" --env-file "$LOGISTICA_ENV_FILE")
IMAGEN_HERRAMIENTAS=logistica-prueba-herramientas:local

paso() { printf '\n\033[1m== %s\033[0m\n' "$*"; }
ok() { printf '  \033[32mOK\033[0m %s\n' "$*"; }
falla() { printf '  \033[31mFALLA\033[0m %s\n' "$*" >&2; exit 1; }

esperar() { # esperar <descripción> <segundos> <comando...>
  local descripcion="$1" limite="$2"; shift 2
  local inicio=$SECONDS
  until "$@" >/dev/null 2>&1; do
    (( SECONDS - inicio > limite )) && falla "tiempo agotado esperando: $descripcion"
    sleep 2
  done
  ok "$descripcion ($(( SECONDS - inicio )) s)"
}

# psql como superusuario dentro del contenedor (sin contraseña: socket local).
psql_bd() { "${COMPOSE[@]}" exec -T postgres psql -U postgres -d logistica_db -v ON_ERROR_STOP=1 -qAtX "$@"; }

# .env y secretos de prueba (DOMINIO=localhost: Caddy usa su CA interna, sin Let's Encrypt). Los valores tienen que
# pasar verificar-env.sh, que corre al principio de migrar.sh: por eso no son "local" ni "*.invalid".
preparar_entorno() {
  mkdir -p "$PRUEBA_DIR"
  chmod 700 "$PRUEBA_DIR"
  bash "$PRODUCCION/crear-secretos.sh" --dir "$PRUEBA_DIR/secretos" --prueba >/dev/null
  umask 077
  cat >"$LOGISTICA_ENV_FILE" <<EOF
DOMINIO=localhost
ACME_EMAIL=pruebas@ejemplo.test
SECRETOS_DIR=$PRUEBA_DIR/secretos
VERSION=prueba
POSTGRES_DB=logistica_db
RED_FRONTAL_SUBNET=172.30.10.0/24
CADDY_IP=172.30.10.10
PUERTO_HTTP=$PUERTO_HTTP
PUERTO_HTTPS=$PUERTO_HTTPS
AZURE_ENDPOINT=https://azure-de-prueba.test/
AZURE_MODEL_ID=planillas-gastos-v1
EMPRESA_NIT=999999999
ADMIN_INICIAL_EMAIL=admin@prueba.test
SHAREPOINT_HABILITADO=false
EOF
  umask 022
}

# age y rclone para los scripts de respaldo, sin instalarlos en el equipo: corren en un contenedor que ve
# PRUEBA_DIR con la misma ruta. En el servidor son los paquetes de Ubuntu (preparar-servidor.sh).
preparar_herramientas() {
  if ! docker image inspect "$IMAGEN_HERRAMIENTAS" >/dev/null 2>&1; then
    docker build -q -t "$IMAGEN_HERRAMIENTAS" - >/dev/null <<'EOF'
FROM alpine:3.22
RUN apk add --no-cache age rclone
EOF
  fi
  mkdir -p "$PRUEBA_DIR/bin" "$PRUEBA_DIR/tmp"
  for h in age age-keygen rclone; do
    # age lee de stdin (-i); rclone no, y con -i se queda esperando una entrada que nunca se cierra.
    local interactivo="-i"
    [[ "$h" == rclone ]] && interactivo=""
    cat >"$PRUEBA_DIR/bin/$h" <<EOF
#!/usr/bin/env bash
exec docker run --rm $interactivo --network none -u "\$(id -u):\$(id -g)" -v "$PRUEBA_DIR:$PRUEBA_DIR" -w "\$PWD" \\
  -e RCLONE_CONFIG=/dev/null $IMAGEN_HERRAMIENTAS $h "\$@"
EOF
    chmod 755 "$PRUEBA_DIR/bin/$h"
  done
  export PATH="$PRUEBA_DIR/bin:$PATH"
  export TMPDIR="$PRUEBA_DIR/tmp"
}

cliente() { python3 "$PRUEBAS/cliente_api.py" --url "$URL" --estado "$PRUEBA_DIR/cuenta-admin.json" "$@"; }
