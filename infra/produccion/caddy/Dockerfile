# syntax=docker/dockerfile:1.7
# Caddy con los estáticos del frontend. Contexto: la raíz del repositorio (ver .dockerignore).
#
#   docker build -f infra/produccion/caddy/Dockerfile -t logistica-caddy .

ARG NODE_VERSION=24
ARG CADDY_VERSION=2

# ---------------------------------------------------------------- build del frontend
FROM node:${NODE_VERSION}-alpine AS frontend
WORKDIR /src
ENV CI=true NPM_CONFIG_FUND=false NPM_CONFIG_AUDIT=false NPM_CONFIG_UPDATE_NOTIFIER=false
COPY LogisticaFrontend/package.json LogisticaFrontend/package-lock.json ./
RUN npm ci
COPY LogisticaFrontend/ ./
RUN npm run build

# ---------------------------------------------------------------- Caddy
FROM caddy:${CADDY_VERSION}-alpine AS caddy
COPY infra/produccion/Caddyfile /etc/caddy/Caddyfile
COPY --from=frontend /src/dist /srv
# Falla el build si el Caddyfile no es válido (con un dominio cualquiera: el real llega por variable al arrancar).
RUN DOMINIO=validacion.invalid ACME_EMAIL=validacion@validacion.invalid \
    caddy validate --config /etc/caddy/Caddyfile --adapter caddyfile
