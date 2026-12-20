#!/usr/bin/env bash
# Crea la carpeta de secretos de producción y los archivos que el compose monta como Docker secrets.
# Nunca sobrescribe un secreto que ya existe (se puede correr de nuevo sin riesgo).
#
#   sudo infra/produccion/crear-secretos.sh                         # /etc/logistica/secretos
#   infra/produccion/crear-secretos.sh --dir ~/secretos-prueba --prueba
#   infra/produccion/crear-secretos.sh --dir ~/secretos-ejemplo --ejemplo
#
# Genera al azar las contraseñas de PostgreSQL (postgres, logistica_owner, logistica_app). Los demás quedan
# vacíos para que usted los llene: azure_api_key, sharepoint.pfx, sharepoint_pfx_password,
# admin_inicial_password y, si se usa Movi, claude_api_key (o gemini_api_key) (docs/despliegue.md).
#
#   --prueba  : además llena azure_api_key y admin_inicial_password con valores de prueba al azar (local).
#   --ejemplo : escribe los valores de ejemplo de appsettings.example.json (la API debe negarse a arrancar).
set -euo pipefail

DIR=/etc/logistica/secretos
MODO=produccion
while (( $# )); do
  case "$1" in
    --dir) DIR="$2"; shift 2 ;;
    --prueba) MODO=prueba; shift ;;
    --ejemplo) MODO=ejemplo; shift ;;
    *) echo "Uso: $0 [--dir CARPETA] [--prueba|--ejemplo]" >&2; exit 2 ;;
  esac
done

al_azar() { openssl rand -hex 32; }

umask 077
mkdir -p "$DIR"
# En el servidor: de root y del grupo docker (750), para que "docker compose" lo use sin sudo. Quien está en
# el grupo docker ya puede leer cualquier secreto a través de Docker, así que no se abre nada nuevo.
if [[ $EUID -eq 0 ]] && getent group docker >/dev/null; then
  chown root:docker "$DIR"
  chmod 750 "$DIR"
else
  chmod 700 "$DIR"
fi

creados=()
escribir() { # escribir <archivo> <valor>: solo si no existe
  local archivo="$DIR/$1"
  if [[ -e "$archivo" ]]; then
    return 0
  fi
  printf '%s' "$2" >"$archivo"
  # Legibles dentro de los contenedores (PostgreSQL corre como UID 70 y la API como 1654). La carpeta
  # (700, de root) es la que impide leerlos en el servidor.
  chmod 444 "$archivo"
  creados+=("$1")
}

case "$MODO" in
  ejemplo)
    escribir postgres_password cambia_esta_password
    escribir db_owner_password tu_password
    escribir db_app_password tu_password
    escribir azure_api_key "<tu-api-key>"
    ;;
  *)
    escribir postgres_password "$(al_azar)"
    escribir db_owner_password "$(al_azar)"
    escribir db_app_password "$(al_azar)"
    if [[ "$MODO" == prueba ]]; then
      escribir azure_api_key "prueba-$(al_azar)"
    else
      escribir azure_api_key ""
    fi
    ;;
esac
escribir sharepoint.pfx ""
escribir sharepoint_pfx_password ""
escribir claude_api_key "" # Movi (opcional): vacío = asistente no disponible
escribir gemini_api_key "" # Movi con Gemini (MOVI_PROVEEDOR=gemini)
if [[ "$MODO" == prueba ]]; then
  # Frase de prueba de 12+ caracteres que pasa la lista de contraseñas prohibidas.
  escribir admin_inicial_password "Prueba-$(openssl rand -hex 12)"
else
  escribir admin_inicial_password ""
fi

echo "Secretos en $DIR"
if (( ${#creados[@]} )); then
  echo "  creados: ${creados[*]}"
else
  echo "  ya existían todos; no se cambió nada."
fi
for f in azure_api_key admin_inicial_password; do
  [[ -s "$DIR/$f" ]] || echo "  pendiente: llenar $DIR/$f (docs/despliegue.md)"
done
