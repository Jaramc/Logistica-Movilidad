#!/usr/bin/env bash
# Arranque de la API en el contenedor: lee los secretos montados en /run/secrets (Docker secrets, archivos
# fuera del repositorio) y los pasa a la configuración de .NET como variables de entorno del proceso.
# Nunca se imprimen. Los secretos opcionales vacíos se ignoran.
set -euo pipefail

SECRETOS=/run/secrets

leer() { # leer <nombre>: contenido del secreto sin el salto de línea final, o vacío si no existe
  local archivo="$SECRETOS/$1"
  [[ -r "$archivo" ]] || return 0
  local valor
  valor="$(<"$archivo")"
  printf '%s' "${valor%$'\n'}"
}

# Cadena de conexión del rol de la aplicación (sin privilegios de dueño).
password_app="$(leer db_app_password)"
if [[ -z "$password_app" ]]; then
  echo "Falta el secreto db_app_password." >&2
  exit 1
fi
if [[ ! "$password_app" =~ ^[A-Za-z0-9_-]+$ ]]; then
  echo "db_app_password solo puede tener letras, números, - y _ (va dentro de la cadena de conexión)." >&2
  exit 1
fi
export ConnectionStrings__DefaultConnection="Host=${BD_HOST:-postgres};Port=${BD_PUERTO:-5432};Database=${POSTGRES_DB:?Falta POSTGRES_DB};Username=logistica_app;Password=${password_app};GSS Encryption Mode=Disable"
unset password_app

# Azure Document Intelligence (obligatorio en Production: sin él la API no arranca).
azure="$(leer azure_api_key)"
[[ -n "$azure" ]] && export AzureDocumentIntelligence__ApiKey="$azure"
unset azure

# Certificado de SharePoint: solo si está habilitado. La ruta la fija el compose (/run/secrets/sharepoint_pfx).
pfx_clave="$(leer sharepoint_pfx_password)"
[[ -n "$pfx_clave" ]] && export SharePoint__CertificadoClave="$pfx_clave"
unset pfx_clave

# Movi (opcional): sin clave el asistente queda "no disponible".
claude="$(leer claude_api_key)"
[[ -n "$claude" ]] && export Claude__ApiKey="$claude"
unset claude
gemini="$(leer gemini_api_key)"
[[ -n "$gemini" ]] && export Gemini__ApiKey="$gemini"
unset gemini

# Primer administrador (SECURITY.md §2): solo mientras el archivo tenga contenido. Después se vacía.
admin="$(leer admin_inicial_password)"
[[ -n "$admin" ]] && export ADMIN_INICIAL_PASSWORD="$admin"
unset admin

exec "$@"
