#!/usr/bin/env bash
# Healthcheck de la API sin curl ni wget en la imagen: una petición HTTP/1.0 por /dev/tcp de bash.
# Host: el dominio, porque AllowedHosts solo acepta ese nombre. X-Forwarded-Proto: https desde loopback
# (ForwardedHeaders confía en 127.0.0.1), así la API responde igual que detrás de Caddy.
set -euo pipefail
exec 3<>"/dev/tcp/127.0.0.1/${ASPNETCORE_HTTP_PORTS:-8080}"
printf 'GET /health/ready HTTP/1.0\r\nHost: %s\r\nX-Forwarded-Proto: https\r\nConnection: close\r\n\r\n' \
  "${AllowedHosts:-localhost}" >&3
IFS= read -r -t 5 linea <&3
[[ "$linea" == HTTP/1.?" 200"* ]]
