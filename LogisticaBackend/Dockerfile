# syntax=docker/dockerfile:1.7
# Imagen de producción de la API y bundle de migraciones (docs/despliegue.md).
# Contexto: la raíz del repositorio (ver .dockerignore).
#
#   docker build -f LogisticaBackend/Dockerfile --target api         -t logistica-api .
#   docker build -f LogisticaBackend/Dockerfile --target migraciones -t logistica-migraciones .
#
# - Compila con el SDK de .NET 10; la imagen final solo trae el runtime de ASP.NET (Ubuntu 24.04), sin SDK.
# - Corre como el usuario sin privilegios "app" (UID 1654) que traen las imágenes de .NET.
# - SkiaSharp usa SkiaSharp.NativeAssets.Linux.NoDependencies: libSkiaSharp.so va en la publicación y no
#   necesita fontconfig ni freetype del sistema.
# - PDFsharp 6.2.4 no usa fuentes del sistema: el expediente se arma con Liberation Sans incrustada en el
#   ensamblado (FuentesExpediente). es-CO y los formatos de moneda necesitan ICU, que trae la imagen.

ARG DOTNET_VERSION=10.0

# ---------------------------------------------------------------- compilación
FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS compilacion
WORKDIR /src/LogisticaBackend
ENV DOTNET_NOLOGO=true DOTNET_CLI_TELEMETRY_OPTOUT=true
# Primero solo el .csproj: la restauración queda en caché mientras no cambien los paquetes.
COPY LogisticaBackend/LogisticaBackend.csproj ./
RUN dotnet restore LogisticaBackend.csproj -r linux-x64
COPY LogisticaBackend/ ./
# Solo linux-x64 (el VPS): sin los binarios nativos de Windows y macOS que trae SkiaSharp.
RUN dotnet publish LogisticaBackend.csproj -c Release -r linux-x64 --self-contained false -o /publicacion --no-restore -p:UseAppHost=false \
    && rm -f /publicacion/appsettings.example.json /publicacion/*.pdb

# ---------------------------------------------------------------- bundle de migraciones
FROM compilacion AS bundle
# La misma versión que dotnet-tools.json (rollForward: false).
ARG EF_VERSION=10.0.14
RUN dotnet tool install --tool-path /herramientas dotnet-ef --version "${EF_VERSION}"
RUN /herramientas/dotnet-ef migrations bundle --project LogisticaBackend.csproj --configuration Release \
        --output /bundle/efbundle --verbose \
    && chmod 755 /bundle/efbundle

# ---------------------------------------------------------------- base de ejecución
FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION} AS base
ENV DOTNET_NOLOGO=true \
    DOTNET_CLI_TELEMETRY_OPTOUT=true \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false \
    TZ=America/Bogota

# ---------------------------------------------------------------- migraciones (se corren a mano)
# Se conecta como logistica_owner con la contraseña del secreto db_owner_password. Ver infra/produccion/migrar.sh.
FROM base AS migraciones
WORKDIR /migraciones
# efbundle es un ejecutable "single-file": se extrae en /tmp (tmpfs en el compose; la raíz es de solo lectura).
ENV DOTNET_BUNDLE_EXTRACT_BASE_DIR=/tmp/efbundle
COPY --from=bundle /bundle/efbundle ./efbundle
COPY --chmod=755 infra/produccion/api/migraciones-entrypoint.sh /usr/local/bin/migraciones-entrypoint
USER $APP_UID
ENTRYPOINT ["/usr/local/bin/migraciones-entrypoint"]

# ---------------------------------------------------------------- API
FROM base AS api
WORKDIR /app
# Carpetas de los volúmenes (almacén y llaves de Data Protection). Un volumen con nombre nuevo hereda
# el dueño y los permisos de la imagen: solo el usuario app puede leerlas.
RUN mkdir -p /var/lib/logistica/almacen /var/lib/logistica/dp-keys \
    && chown -R "$APP_UID:$APP_UID" /var/lib/logistica \
    && chmod 700 /var/lib/logistica/almacen /var/lib/logistica/dp-keys
# Los binarios son de root y de solo lectura para la app.
COPY --from=compilacion /publicacion ./
COPY --chmod=755 infra/produccion/api/entrypoint.sh /usr/local/bin/logistica-entrypoint
COPY --chmod=755 infra/produccion/api/healthcheck.sh /usr/local/bin/logistica-healthcheck
ENV ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    Almacen__Ruta=/var/lib/logistica/almacen \
    Seguridad__RutaClavesDataProtection=/var/lib/logistica/dp-keys \
    BaseDatos__AplicarMigraciones=false
USER $APP_UID
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=5s --start-period=60s --retries=3 CMD ["/usr/local/bin/logistica-healthcheck"]
ENTRYPOINT ["/usr/local/bin/logistica-entrypoint"]
CMD ["dotnet", "LogisticaBackend.dll"]
