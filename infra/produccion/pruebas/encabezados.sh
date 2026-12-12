#!/usr/bin/env bash
# Pruebas de encabezados contra Caddy (pendiente de docs/e2e-hallazgos.md): con el stack de levantar.sh.
#   - Frontend: los encabezados EXACTOS de SECURITY.md §4 (CSP, HSTS, etc.), también en rutas de la SPA.
#   - El index.html y el CSS no cargan nada de otro origen, y las fuentes salen de /assets con caché larga.
#   - /api: conserva la CSP propia de la API (Caddy no la pisa).
#   - Ninguna respuesta lleva el encabezado Server.
#   - HTTP redirige a HTTPS, el límite de tamaño de petición y /health no se publica.
#   - Los logs de acceso son JSON y no traen cookies ni Authorization.
#
#   infra/produccion/pruebas/encabezados.sh [URL]     (por defecto https://localhost:8443)
set -euo pipefail
# shellcheck source=comun.sh
source "$(dirname "$0")/comun.sh"
URL="${1:-$URL}"

CSP_FRONTEND="default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' blob:; font-src 'self'; connect-src 'self'; frame-src 'none'; object-src 'none'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'; upgrade-insecure-requests"
# La de la API sale del código (EncabezadosSeguridad.Csp), que es más estricta que la que cita SECURITY.md.
CSP_API="$(grep -o 'Csp = "[^"]*"' "$RAIZ/LogisticaBackend/Middleware/EncabezadosSeguridad.cs" | cut -d'"' -f2)"
[[ -n "$CSP_API" ]] || falla "no se encontró la CSP de la API en EncabezadosSeguridad.cs"
PERMISSIONS="camera=(), microphone=(), geolocation=(), payment=(), usb=()"
HSTS="max-age=31536000; includeSubDomains"

fallas=0
TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT

# pedir <nombre> <curl args...>: guarda encabezados en $TMP/<nombre>.h y el cuerpo en $TMP/<nombre>.b
pedir() {
  local nombre="$1"; shift
  curl -sk -o "$TMP/$nombre.b" -D "$TMP/$nombre.h" "$@" || true
}
estado() { head -n1 "$TMP/$1.h" | awk '{print $2}'; }
valor() { # valor <nombre> <encabezado>: valor exacto (sin \r), vacío si no está
  grep -i "^$2:" "$TMP/$1.h" | head -n1 | cut -d: -f2- | sed 's/^ *//; s/\r$//'
}
es() { # es <descripción> <obtenido> <esperado>
  if [[ "$2" == "$3" ]]; then ok "$1"; else printf '  \033[31mFALLA\033[0m %s\n      obtenido: %s\n      esperado: %s\n' "$1" "$2" "$3" >&2; fallas=$((fallas + 1)); fi
}
sin() { # sin <nombre> <encabezado>
  if grep -qi "^$2:" "$TMP/$1.h"; then printf '  \033[31mFALLA\033[0m %s trae %s: %s\n' "$1" "$2" "$(valor "$1" "$2")" >&2; fallas=$((fallas + 1)); else ok "$1 sin encabezado $2"; fi
}
encabezados_frontend() { # encabezados_frontend <nombre>
  es "$1: Content-Security-Policy (SECURITY.md §4)" "$(valor "$1" Content-Security-Policy)" "$CSP_FRONTEND"
  es "$1: X-Content-Type-Options" "$(valor "$1" X-Content-Type-Options)" "nosniff"
  es "$1: X-Frame-Options" "$(valor "$1" X-Frame-Options)" "DENY"
  es "$1: Referrer-Policy" "$(valor "$1" Referrer-Policy)" "no-referrer"
  es "$1: Permissions-Policy" "$(valor "$1" Permissions-Policy)" "$PERMISSIONS"
  es "$1: Strict-Transport-Security" "$(valor "$1" Strict-Transport-Security)" "$HSTS"
  sin "$1" Server
}

paso "Frontend: $URL/"
pedir raiz "$URL/"
es "raíz: estado" "$(estado raiz)" "200"
encabezados_frontend raiz
es "raíz: Cache-Control" "$(valor raiz Cache-Control)" "no-cache"
if grep -q '<div id="root">' "$TMP/raiz.b"; then ok "raíz: es el index.html de la SPA"; else echo "  FALLA raíz no es el index.html" >&2; fallas=$((fallas + 1)); fi

paso "Frontend: ruta de la SPA (fallback a index.html)"
pedir spa "$URL/viajes/123"
es "ruta SPA: estado" "$(estado spa)" "200"
encabezados_frontend spa

paso "Frontend: archivos de /assets"
asset="$(grep -o '/assets/[^"]*\.js' "$TMP/raiz.b" | head -n1)"
[[ -n "$asset" ]] || falla "el index.html no referencia ningún /assets/*.js"
pedir asset "$URL$asset"
es "$asset: estado" "$(estado asset)" "200"
encabezados_frontend asset
es "$asset: Cache-Control" "$(valor asset Cache-Control)" "public, max-age=31536000, immutable"
pedir asset404 "$URL/assets/no-existe-$$.js"
es "/assets inexistente: 404 (no el index.html)" "$(estado asset404)" "404"
sin asset404 Server

paso "Frontend: nada de otros orígenes (la CSP lo bloquearía)"
css="$(grep -o '/assets/[^"]*\.css' "$TMP/raiz.b" | head -n1)"
[[ -n "$css" ]] || falla "el index.html no referencia ningún /assets/*.css"
pedir css "$URL$css"
es "$css: estado" "$(estado css)" "200"
# Lo que el navegador cargaría solo: @import y url() del CSS, y src/href del HTML. El aviso de licencia de Tailwind no cuenta.
externos="$({ grep -oiE "(@import[^;]*|url\([\"']?)(https?:)?//[^)\"' ;]+" "$TMP/css.b"; grep -oiE "(src|href)=\"(https?:)?//[^\"]+" "$TMP/raiz.b"; } || true)"
es "ni el index.html ni el CSS cargan nada de afuera" "$externos" ""
fuentes="$(grep -oE '/assets/[^)"]+\.woff2' "$TMP/css.b" | sort -u)"
es "el CSS trae las 9 fuentes propias (.woff2)" "$(grep -c . <<<"$fuentes")" "9"
malas=""
while read -r f; do
  pedir fuente "$URL$f"
  [[ "$(estado fuente)" == 200 && "$(valor fuente Content-Type)" == font/woff2 && "$(head -c4 "$TMP/fuente.b")" == wOF2 &&
     "$(valor fuente Cache-Control)" == "public, max-age=31536000, immutable" ]] || malas+="$f "
done <<<"$fuentes"
es "las fuentes llegan como font/woff2 y con caché larga" "$malas" ""

paso "API: conserva su propia CSP"
pedir api "$URL/api/auth/antiforgery"
es "/api/auth/antiforgery: estado" "$(estado api)" "204"
es "/api: Content-Security-Policy de la API" "$(valor api Content-Security-Policy)" "$CSP_API"
es "/api: X-Content-Type-Options" "$(valor api X-Content-Type-Options)" "nosniff"
es "/api: X-Frame-Options" "$(valor api X-Frame-Options)" "DENY"
es "/api: Strict-Transport-Security" "$(valor api Strict-Transport-Security)" "$HSTS"
es "/api: Cache-Control" "$(valor api Cache-Control)" "no-store"
sin api Server
cookie="$(grep -i '^set-cookie: XSRF-TOKEN' "$TMP/api.h" | head -n1)"
if [[ "$cookie" == *"secure"* ]]; then
  ok "/api: la cookie XSRF-TOKEN sale con Secure (la API ve HTTPS por X-Forwarded-Proto)"
else
  echo "  FALLA cookie XSRF-TOKEN sin Secure: $cookie" >&2; fallas=$((fallas + 1))
fi
pedir api401 "$URL/api/ruta-que-no-existe"
es "/api sin sesión: 401" "$(estado api401)" "401"
es "/api 401: CSP de la API" "$(valor api401 Content-Security-Policy)" "$CSP_API"
sin api401 Server

paso "HTTP → HTTPS, tamaño y rutas internas"
pedir http "http://localhost:${PUERTO_HTTP}/viajes"
es "HTTP: redirección permanente" "$(estado http)" "308"
es "HTTP: a HTTPS" "$(valor http Location)" "https://localhost/viajes"
sin http Server
head -c $((21 * 1024 * 1024)) /dev/zero >"$TMP/grande.bin"
pedir grande -X POST -H 'Content-Type: application/octet-stream' --data-binary "@$TMP/grande.bin" "$URL/api/planillas/extraer"
es "petición de 21 MB: 413 en Caddy" "$(estado grande)" "413"
pedir salud "$URL/health/ready"
if grep -qi 'healthy' "$TMP/salud.b"; then echo "  FALLA /health/ready se ve desde fuera" >&2; fallas=$((fallas + 1)); else ok "/health/ready no se publica (lo atiende la SPA)"; fi

paso "Logs de acceso de Caddy"
marca_cookie="cookie-secreta-$RANDOM$RANDOM"
marca_auth="token-secreto-$RANDOM$RANDOM"
curl -sk -o /dev/null -H "Cookie: __Host-logistica=$marca_cookie" -H "Authorization: Bearer $marca_auth" \
  -H "X-XSRF-TOKEN: $marca_auth" "$URL/api/auth/me" || true
sleep 1
"${COMPOSE[@]}" logs --no-log-prefix --since 2m caddy >"$TMP/caddy.log" 2>&1
if grep -q '"uri":"/api/auth/me"' "$TMP/caddy.log"; then ok "la petición quedó en el log de acceso"; else echo "  FALLA no aparece en el log" >&2; fallas=$((fallas + 1)); fi
if grep -q -e "$marca_cookie" -e "$marca_auth" "$TMP/caddy.log"; then
  echo "  FALLA el log trae la cookie o el Authorization" >&2; fallas=$((fallas + 1))
else
  ok "el log no trae cookies, Authorization ni X-XSRF-TOKEN"
fi
if grep '"uri":"/api/auth/me"' "$TMP/caddy.log" | tail -n1 | python3 -c 'import json,sys; json.loads(sys.stdin.read())' 2>/dev/null; then
  ok "el log de acceso es JSON"
else
  echo "  FALLA el log de acceso no es JSON" >&2; fallas=$((fallas + 1))
fi

echo
if (( fallas )); then
  echo "Encabezados: $fallas falla(s)." >&2
  exit 1
fi
echo "Encabezados: todo bien."
