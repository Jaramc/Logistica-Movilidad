# Despliegue en producción

Guía para poner Logística & Movilidad en un servidor propio, paso a paso, en una sola sesión. Está escrita para alguien que no
administra servidores todos los días. Los comandos se copian tal cual, salvo lo que va entre `<...>`.

**Qué queda funcionando:** un VPS con Ubuntu 24.04 que corre tres contenedores. La base de datos y la API nunca se exponen a
internet: solo Caddy recibe tráfico, por los puertos 80 y 443, y saca el certificado HTTPS solo.

```
internet ──443──▶ caddy ──/api/*──▶ api ──▶ postgres
                    └── panel (archivos estáticos de LogisticaFrontend)
```

Todo lo de producción está en [`infra/produccion/`](../infra/produccion):

| Archivo | Para qué |
| --- | --- |
| `preparar-servidor.sh` | Deja listo un Ubuntu 24.04 nuevo: usuario `despliegue`, SSH solo con llave, firewall, fail2ban, actualizaciones de seguridad, Docker, hora de Bogotá y swap. Se puede repetir. |
| `docker-compose.prod.yml` | Los tres servicios (postgres, api, caddy), las redes, los volúmenes y los secretos. También el servicio de migraciones. |
| `.env.example` | Plantilla de la configuración que **no** es secreta (dominio, NIT, SharePoint…). |
| `crear-secretos.sh` | Crea `/etc/logistica/secretos` y las contraseñas de PostgreSQL al azar. |
| `poner-secreto.sh` | Pone o cambia un secreto sin que quede en pantalla ni en el historial. |
| `verificar-env.sh` | Dice qué variables del `.env` faltan o siguen con el valor de ejemplo, sin mostrar los valores. Lo corren primero `migrar.sh` y `actualizar.sh`. |
| `migrar.sh` | Aplica las migraciones como `logistica_owner` y vuelve a fijar los permisos mínimos de `logistica_app`. |
| `actualizar.sh` | Respaldo previo, código nuevo, imágenes, migraciones y arranque. |
| `Caddyfile` | HTTPS, encabezados de seguridad del panel (SECURITY.md §4), `/api` hacia la API, límite de tamaño y log sin cookies. |
| `respaldo/` | Respaldo diario cifrado (systemd), subida con rclone y `restaurar.sh`. |
| `pruebas/` | Pruebas locales con Docker (no se usan en el servidor). Ver [Pruebas en local](#pruebas-en-local). |

> **Reglas de oro.** Ninguna contraseña, clave o certificado va en el repositorio, en el `.env` ni en una imagen: van como
> archivos en `/etc/logistica/secretos`. La llave **privada** de los respaldos nunca vive en el servidor.

---

## Antes de empezar: qué necesita a la mano

- Un computador con una terminal y una **llave SSH**. Si no tiene una, en PowerShell o en una terminal de Linux/macOS:
  `ssh-keygen -t ed25519 -C "despliegue logistica"`. La pública es el archivo que termina en `.pub`.
- Acceso al DNS del dominio de la empresa, para crear el subdominio (lo hace quien administre el dominio).
- La clave y el endpoint de **Azure Document Intelligence** y el **NIT** de la empresa.
- El correo de quien será el **primer administrador** y una app autenticadora en su celular (Google o Microsoft Authenticator).
- Un gestor de contraseñas de la empresa, para guardar la llave privada de los respaldos y la contraseña del administrador.
- Cerca de dos horas. El paso que más espera es el DNS.

---

## 1. Comprar el servidor

1. En Contabo, compre un **Cloud VPS 10** (4 vCPU, 8 GB de RAM, 75 GB NVMe), región **US**, imagen **Ubuntu 24.04**.
2. En "Login & password", pegue su llave SSH pública. Si el formulario obliga a poner una contraseña de root, ponga una larga al
   azar y guárdela en el gestor: el paso 3 apaga el acceso con contraseña.
3. Anote la **IP pública** del servidor que llega en el correo de bienvenida.

## 2. Apuntar el subdominio

Quien administre el DNS crea un registro **A**: `<subdominio>` → IP del servidor (por ejemplo `logistica.suempresa.co`). Si el
servidor tiene IPv6 y lo quiere usar, también un **AAAA**. Desde ahora este documento lo llama `DOMINIO`.

Compruebe desde su computador que ya resuelve. Puede tardar desde minutos hasta unas horas:

```bash
nslookup <DOMINIO>
```

Caddy no puede sacar el certificado mientras el nombre no apunte al servidor. Mientras tanto puede seguir con los pasos 3 a 7.

## 3. Preparar el servidor

**Antes de conectarse**, configure SSH en su computador para que mantenga viva la sesión. Contabo corta las que pasan un rato sin
actividad, y eso puede dejar un paso a medias (por ejemplo, la construcción del paso 7). Se hace una sola vez.

En Windows (PowerShell):

```powershell
New-Item -ItemType Directory -Force "$env:USERPROFILE\.ssh" | Out-Null
Add-Content "$env:USERPROFILE\.ssh\config" "`nHost *`n    ServerAliveInterval 30"
```

En Linux o macOS:

```bash
mkdir -p ~/.ssh && chmod 700 ~/.ssh
printf '\nHost *\n    ServerAliveInterval 30\n' >> ~/.ssh/config && chmod 600 ~/.ssh/config
```

Entre como root con su llave y corra el script. Todavía no ha clonado el repositorio, así que descárguelo solo a él y **léalo
antes de correrlo**:

```bash
ssh root@<IP>
curl -fsSLO https://raw.githubusercontent.com/Jaramc/Logistica-Movilidad/main/infra/produccion/preparar-servidor.sh
less preparar-servidor.sh
bash preparar-servidor.sh
```

Si el repositorio es privado, copie el archivo desde su computador: `scp infra/produccion/preparar-servidor.sh root@<IP>:`.

**Si al conectarse le pide la contraseña de root**, su llave no quedó en el servidor (no se pegó al comprarlo) y el archivo
`/root/.ssh/authorized_keys` está vacío. Instálela **antes** de correr el script, porque de ahí saca la llave de `despliegue`. Cada
comando de conexión pide la contraseña de root.

1. Desde su computador, en Windows (PowerShell):

   ```powershell
   type $env:USERPROFILE\.ssh\id_ed25519.pub | ssh root@<IP> "mkdir -p ~/.ssh && chmod 700 ~/.ssh && tr -d '\r' >> ~/.ssh/authorized_keys && chmod 600 ~/.ssh/authorized_keys"
   ```

   En Linux o macOS: `ssh-copy-id -i ~/.ssh/id_ed25519.pub root@<IP>`.
2. Compruebe que es la misma llave: las dos huellas (`SHA256:...`) deben ser iguales.

   ```powershell
   ssh-keygen -lf $env:USERPROFILE\.ssh\id_ed25519.pub
   ssh root@<IP> "ssh-keygen -lf ~/.ssh/authorized_keys"
   ```

3. Vuelva a entrar con `ssh root@<IP>`. Ya no debe pedir la contraseña de root (sí la de la llave, si le puso una).

> **No acepte `do-release-upgrade`.** Al entrar, el servidor ofrece pasar a Ubuntu 26.04. No lo haga: `preparar-servidor.sh` y toda
> esta guía están hechos para 24.04, que tiene soporte hasta 2029. Las actualizaciones de seguridad de 24.04 se instalan solas.

El script crea el usuario `despliegue` con la misma llave de root (o la de `--llave archivo.pub`), instala Docker y deja el
firewall abierto solo en 22, 80 y 443. Al final muestra un resumen: lo que hizo (**hecho**) y lo que ya estaba (**ya estaba**).

**Antes de cerrar la sesión de root**, abra OTRA terminal y compruebe que entra con el usuario nuevo:

```bash
ssh despliegue@<IP>
sudo -n whoami # debe responder: root
docker ps      # no debe dar error de permisos (si lo da, salga y vuelva a entrar)
```

No use `sudo -v` para esto: `despliegue` está en el grupo `sudo`, y `sudo -v` pide contraseña si alguna regla la pide, aunque la de
`/etc/sudoers.d/despliegue` no la pida.

Si funciona, ya puede cerrar la de root. Desde aquí todo se hace como `despliegue`. `ssh root@<IP>` ya no debe dejarlo entrar.

> El script se puede volver a correr cuando quiera (por ejemplo, después de cambiar algo a mano): no toca lo que ya está bien.

## 4. Clonar el repositorio

```bash
cd /opt/logistica
git clone https://github.com/Jaramc/Logistica-Movilidad.git .
cd infra/produccion
```

Si el repositorio es privado, use una **deploy key** de solo lectura:

1. En el servidor: `ssh-keygen -t ed25519 -f ~/.ssh/github_logistica -N ""`.
2. En GitHub: *Settings → Deploy keys → Add deploy key*. Pegue el contenido de `~/.ssh/github_logistica.pub` y **no** marque
   "Allow write access".
3. Clone con `GIT_SSH_COMMAND="ssh -i ~/.ssh/github_logistica" git clone git@github.com:Jaramc/Logistica-Movilidad.git .`.
4. Deje fijo el uso de esa llave: `git config core.sshCommand "ssh -i ~/.ssh/github_logistica"`.

Todos los comandos que siguen se corren en `/opt/logistica/infra/produccion`. Para escribir menos, defina este atajo (y
agréguelo a `~/.bashrc` para que quede):

```bash
alias dc='docker compose -f /opt/logistica/infra/produccion/docker-compose.prod.yml --env-file /opt/logistica/infra/produccion/.env'
```

## 5. Configuración (`.env`)

```bash
cp .env.example .env
chmod 600 .env
nano .env
```

Cambie como mínimo:

| Variable | Valor |
| --- | --- |
| `DOMINIO` | El subdominio del paso 2, sin `https://` (por ejemplo `logistica.suempresa.co`). |
| `ACME_EMAIL` | Correo de TI: Let's Encrypt avisa ahí si el certificado tiene problemas. |
| `VERSION` | El commit actual: `git rev-parse --short HEAD`. Las imágenes quedan con esa etiqueta y así se puede volver atrás. |
| `AZURE_ENDPOINT` | El endpoint de Azure Document Intelligence (`https://<recurso>.cognitiveservices.azure.com/`). |
| `AZURE_MODEL_ID` | El modelo entrenado de planillas. |
| `EMPRESA_NIT` | El NIT, solo dígitos y sin dígito de verificación. |
| `ADMIN_INICIAL_EMAIL` | El correo del primer administrador. |

Deje `SHAREPOINT_HABILITADO=false` hasta el [paso 11](#11-cuando-llegue-microsoft-365). Lo demás se puede quedar como está.

Compruebe que no faltó nada **antes de construir las imágenes** (paso 7):

```bash
./verificar-env.sh
```

Marca cada variable obligatoria como `ok` o `FALTA` (vacía, o todavía con `local`, `*.invalid` o `<...>`) y no muestra los valores.
`migrar.sh` y `actualizar.sh` lo corren primero y se detienen si falta algo.

> Con los valores de ejemplo, la API también **se niega a arrancar** y dice por qué en `dc logs api`.

## 6. Secretos

```bash
sudo ./crear-secretos.sh
```

Crea `/etc/logistica/secretos` (de root y del grupo docker) con un archivo por secreto. Las tres contraseñas de PostgreSQL
(`postgres_password`, `db_owner_password` y `db_app_password`) se generan al azar y **nadie necesita saberlas**. Los demás quedan
vacíos. Llene estos dos.

> **Ejecute cada comando solo, no en bloque con otros.** El que pide un valor toma como secreto el renglón siguiente de lo que se
> pegue, aunque sea otro comando. Espere la pregunta, pegue el valor y presione Enter.

La clave de Azure se pide sin mostrarse:

```bash
sudo ./poner-secreto.sh azure_api_key
```

Movi, el asistente del panel, es opcional. Si se va a usar, ponga la clave de la API de Claude (se crea en platform.claude.com,
una cuenta aparte de claude.ai) del mismo modo; si se deja vacía, Movi se muestra "no disponible" y el resto del panel funciona
igual:

```bash
sudo ./poner-secreto.sh claude_api_key
```

La cuenta de la API de Claude funciona con saldo prepagado: lo que cargue es el tope de lo que Movi puede gastar. Para usar
Gemini en su lugar, ponga `MOVI_PROVEEDOR=gemini` en `.env` y la clave en `gemini_api_key`.

Para la contraseña del primer administrador, deje que el script la genere:

```bash
sudo ./poner-secreto.sh admin_inicial_password --generar
```

La muestra **una sola vez**: cópiela en ese momento en el gestor de contraseñas. Es temporal: dura 24 horas desde que la API crea
el usuario (paso 8) y sirve una sola vez (SECURITY.md §2). Désela al administrador por un canal seguro.

Si prefiere escribirla usted (sin `--generar`), use una frase de 12 o más caracteres, con varias palabras y sin el nombre de la
empresa, el correo ni el nombre del usuario. La regla: se quitan los números y los símbolos, y las letras que quedan no pueden ser
una palabra común ni menos de 6 (`Colombia#8841` no sirve: queda "colombia").

`sharepoint.pfx` y `sharepoint_pfx_password` se quedan vacíos hasta el paso 11.

## 7. Imágenes, base de datos y migraciones

```bash
dc --profile herramientas build          # api, migraciones y caddy (5 a 10 minutos la primera vez)
dc up -d --wait postgres                 # la primera vez crea los roles logistica_owner y logistica_app
./migrar.sh                              # aplica las migraciones como logistica_owner
```

`migrar.sh` termina con "Migraciones aplicadas.". La API se conecta siempre como `logistica_app`, que solo puede leer y
escribir: no puede cambiar tablas ni borrar la auditoría. Nunca aplica migraciones sola (`BaseDatos:AplicarMigraciones=false`).

> La **primera vez** sale un error `Failed executing DbCommand ... "__EFMigrationsHistory"`. Es normal: la herramienta consulta la
> tabla de migraciones, que todavía no existe, y enseguida la crea. Lo que cuenta es que termine en "Migraciones aplicadas.".

## 8. Arrancar todo y crear el primer administrador

```bash
dc up -d --wait
dc ps                                     # los tres "healthy"
```

Como la base no tiene usuarios, la API crea el administrador con el correo de `ADMIN_INICIAL_EMAIL` y la contraseña temporal.

Compruebe que lo creó:

```bash
dc logs api | grep -i inicial
```

Debe decir "Administrador inicial creado". Si dice "No se pudo crear el administrador inicial", la misma línea trae el motivo (por
ejemplo, `PasswordComun` y su explicación) y el login va a fallar, porque el usuario no existe: ponga otra contraseña con
`--generar` (paso 6) y corra `dc up -d --force-recreate --wait api`. El log está en JSON y las tildes salen como códigos
(`contrase\u00F1a` es "contraseña").

1. El administrador abre `https://<DOMINIO>` y entra con su correo y la contraseña temporal.
2. Configura el 2FA: escanea el QR con la app autenticadora y escribe el código.
3. **Guarda los 10 códigos de recuperación** en el gestor de contraseñas.
4. Cambia la contraseña por una propia.

Apenas termine, borre la contraseña temporal y reinicie la API:

```bash
sudo ./poner-secreto.sh admin_inicial_password --vaciar
dc up -d --force-recreate --wait api
```

Si la temporal vence antes de terminar, ponga una nueva con `poner-secreto.sh admin_inicial_password --generar` y reinicie la API.
Solo se renueva si ese administrador es el único usuario y sigue sin activar.

En una instalación nueva, *Vehículos* trae cuatro placas **ficticias** de ejemplo (`FKP217`, `FKP364`, `GGG831` y `FTW925`): el
repositorio es público y no lleva las reales. Desactívelas y cree los vehículos de la empresa.

## 9. Respaldos

Cada noche a las 2:30 (hora de Bogotá), un timer de systemd:

1. Hace un volcado de la base (`pg_dump -Fc`) y comprueba que se puede leer.
2. Empaqueta los soportes del almacén y las llaves de Data Protection. Sin esas llaves, ninguna sesión ni ningún 2FA sirve
   después de restaurar.
3. **Cifra todo con age** para la llave pública. Sin la llave privada, el archivo no se puede abrir.
4. Guarda 7 copias en `/var/backups/logistica` y sube la copia a M365 con rclone. Allá se conservan las 30 diarias más
   recientes y una mensual por cada uno de los últimos 12 meses.

### 9.1 Llave de cifrado (en SU computador, no en el servidor)

Instale age (`winget install FiloSottile.age` en Windows, `brew install age` o `apt install age` en otros) y genere la llave:

```bash
age-keygen -o logistica-respaldos.key
```

- Guarde `logistica-respaldos.key` (la **privada**) en el gestor de contraseñas de la empresa **y** en una copia fuera de línea
  (por ejemplo, una memoria USB guardada bajo llave). **Si se pierde, los respaldos no sirven para nada.**
- La línea `Public key: age1...` es la pública. Esa sí va al servidor.

Puede tener más de una llave pública (por ejemplo, una de TI y otra de gerencia): cualquiera de las privadas abre el respaldo.

### 9.2 Configurar en el servidor

```bash
echo "age1<la llave pública>" | sudo tee /etc/logistica/respaldo-destinatarios.txt
sudo install -m 600 respaldo/respaldo.conf.example /etc/logistica/respaldo.conf
sudo nano /etc/logistica/respaldo.conf          # revise COMPOSE_DIR y RCLONE_DESTINO
```

### 9.3 Destino remoto con rclone (paso manual)

**SharePoint/OneDrive de la empresa (recomendado cuando haya M365).** El servidor no tiene navegador, así que la autorización
se hace en su computador:

1. En su computador, instale rclone y corra `rclone authorize "onedrive"`. Entre con la cuenta de M365 que va a guardar los
   respaldos (idealmente una cuenta de servicio). rclone imprime un token entre `--->` y `<---`: cópielo.
2. En el servidor: `sudo rclone config`
   - `n` (nuevo remoto), nombre **`m365`**, tipo **`onedrive`**.
   - `client_id` y `client_secret` vacíos, región `global`.
   - "Edit advanced config?" `n`. "Use web browser to automatically authenticate?" **`n`**, y pegue el token del paso 1.
   - Elija `sharepoint` (biblioteca de un sitio) u `onedrive` (de la cuenta) y la biblioteca de documentos.
3. Cree la carpeta y compruebe: `sudo rclone mkdir m365:Respaldos/logistica && sudo rclone lsd m365:Respaldos`.

**Mientras no haya M365, o si la empresa prefiere no usarlo para esto: Contabo Object Storage** (compatible con S3). Compre el
bucket en el panel de Contabo, cree las credenciales S3 y luego:

```bash
sudo rclone config create contabo s3 provider Other endpoint https://<región>.contabostorage.com \
    access_key_id <ACCESS_KEY> secret_access_key <SECRET_KEY> --obscure
```

En `respaldo.conf`, comente `RCLONE_DESTINO=m365:...` y use `RCLONE_DESTINO=contabo:<bucket>`. Con `RCLONE_DESTINO=` vacío, el
respaldo queda solo en el servidor. **No lo deje así**: si se pierde el servidor, se pierde el respaldo.

### 9.4 Activar el timer y probar

```bash
sudo install -m 644 respaldo/logistica-respaldo.service respaldo/logistica-respaldo.timer /etc/systemd/system/
sudo systemctl daemon-reload
sudo systemctl enable --now logistica-respaldo.timer
sudo systemctl start logistica-respaldo.service         # uno ya, para probar
journalctl -u logistica-respaldo -n 30 --no-pager        # debe terminar en "Respaldo terminado"
systemctl list-timers logistica-respaldo.timer           # la próxima corrida
```

Si un respaldo falla, el servicio queda en estado `failed` y el error está en `journalctl -u logistica-respaldo`.

## 10. Verificar

Haga la [lista final](#lista-final-de-verificación) completa antes de dar el sistema por instalado.

## 11. Cuando llegue Microsoft 365

Cuando la empresa tenga el tenant, una persona administradora corre en su computador los scripts de
[`infra/sharepoint/`](../infra/sharepoint/README.md). Esos scripts crean el sitio Viajes, las listas y la app de Entra con su
certificado. De ellos salen:

| Dato | Dónde va |
| --- | --- |
| Tenant id (`TenantId`) | `.env`: `SHAREPOINT_TENANT_ID` |
| Client id de la app del backend (`ClientId`) | `.env`: `SHAREPOINT_CLIENT_ID` |
| Id del sitio (`host,guid,guid`) y su URL | `.env`: `SHAREPOINT_SITIO_ID` y `SHAREPOINT_SITIO_URL` |
| GUID de cada lista: Placas, Viajes, Soportes, Perfiles y Reportes | `.env`: `SHAREPOINT_LISTA_*` |
| Certificado `.pfx` | secreto `sharepoint.pfx` |
| Contraseña del `.pfx` | secreto `sharepoint_pfx_password` |

Los scripts imprimen esos datos como comandos `dotnet user-secrets`. Aquí no se usan: copie solo los valores.

1. Copie el `.pfx` al servidor **sin dejarlo en el repositorio**: `scp app.pfx despliegue@<IP>:/tmp/`.
2. En el servidor:

   ```bash
   sudo ./poner-secreto.sh sharepoint.pfx /tmp/app.pfx && shred -u /tmp/app.pfx
   sudo ./poner-secreto.sh sharepoint_pfx_password
   nano .env          # los SHAREPOINT_* y SHAREPOINT_HABILITADO=true
   dc up -d --force-recreate --wait api
   dc logs --since 5m api | grep -i sharepoint
   ```

3. En unos minutos, la lista Placas de SharePoint se llena con los vehículos del sistema. Si no pasa, los logs de la API dicen
   por qué (permiso `Sites.Selected` sin conceder, GUID equivocado, contraseña del certificado…).
4. Ese mismo día, configure rclone hacia M365 para los respaldos ([9.3](#93-destino-remoto-con-rclone-paso-manual)) si estaba
   usando otro destino.

El certificado vence a los 2 años. Antes de esa fecha, genere uno nuevo con `2-Registrar-AppBackend.ps1` y repita el punto 2.

---

## Actualizar a una versión nueva

```bash
cd /opt/logistica/infra/produccion
./actualizar.sh                  # la última de main
./actualizar.sh <tag o commit>   # una versión específica
```

Si la versión nueva agrega un secreto (por ejemplo `claude_api_key`, de Movi), primero traiga el código con
`git -C /opt/logistica pull --ff-only` y cree el secreto con `sudo ./poner-secreto.sh <nombre>` (o `--vaciar` si no lo
usa): el compose no arranca si falta el archivo.

El script revisa primero el `.env` con `verificar-env.sh` y se detiene si falta algo. Después hace, en orden:

1. Un respaldo cifrado, el mismo de la noche.
2. Trae el código.
3. Construye imágenes nuevas con la etiqueta del commit y cambia `VERSION` en `.env`. Si la construcción falla, no cambia nada.
4. Aplica las migraciones.
5. Reinicia lo que cambió.

El panel queda sin servicio unos segundos, mientras la API nueva arranca. Hágalo fuera del horario de revisión.

Después, mire `dc ps` (todo "healthy") y entre al panel.

### La versión con la app de los conductores

Trae la app web de los conductores en `https://<dominio>/conductor/` (ver [app-conductores.md](app-conductores.md)).
Se actualiza con el `./actualizar.sh` de siempre:

- **Migración:** `AppConductores` (rol `Conductor`; en `conductores`, el usuario de la app y la autorización de datos;
  `sp_item_id` opcional en soportes y reportes, porque lo enviado desde la app no pasa por SharePoint). La aplica
  `actualizar.sh`. No borra datos.
- **No hay secreto nuevo ni variable obligatoria en el `.env`.** Lo que se puede cambiar tiene un valor por defecto:
  `Seguridad__DiasSesionConductor` (30), `Seguridad__VigenciaCodigoConductor` (`72:00:00`) y los límites por hora
  `LoginConductorPorIp` (10 por ventana), `ViajesConductorPorHora` (10), `SoportesConductorPorHora` (60) y
  `ReportesConductorPorHora` (20), como `LimitePeticiones__<nombre>`.
- **Caddy y la CSP no cambian.** El service worker (`/sw-conductor.js`), el manifest
  (`/manifest-conductor.webmanifest`) y los íconos (`/conductor-icono-*.png`) son archivos del frontend, servidos con
  `no-cache` por la regla general, y `/conductor/*` cae en el `index.html`.
- Para volver atrás, la migración anterior es `20261221213254_CargaDesdeOficina`.

Después de actualizar, abra `https://<dominio>/conductor/` en un celular: debe mostrar "Ingresar" y ofrecer instalar
la app. Para probarla, cree un conductor de prueba con datos inventados y dele acceso desde Conductores.

### Volver atrás

Las imágenes anteriores no se borran: `docker image ls 'logistica-*'` las lista con su etiqueta.

**Si la versión nueva NO traía migraciones**, basta con volver a la etiqueta anterior:

```bash
sed -i 's/^VERSION=.*/VERSION=<etiqueta anterior>/' .env
dc up -d --wait
```

**Si traía migraciones**, la base ya quedó en el esquema nuevo y la versión anterior puede no funcionar con él. Hay dos caminos:

- **Deshacer las migraciones** con el bundle de la versión NUEVA, que es el que las conoce. Hágalo **antes** de cambiar
  `VERSION`: `./migrar.sh <NombreDeLaÚltimaMigraciónAnterior>`. Sirve si las migraciones nuevas no borraron datos. Los nombres
  están en `LogisticaBackend/Data/Migrations`.
- **Restaurar el respaldo** que `actualizar.sh` hizo antes de empezar (siguiente sección), con `VERSION` en la anterior. Es lo
  más seguro, pero se pierde lo que se haya hecho después de actualizar.

Para limpiar imágenes viejas cuando ya no las necesite: `docker image prune` y `docker image rm logistica-api:<etiqueta>`.

## Restaurar un respaldo

Sirve para un servidor nuevo (después de perder el anterior) o para volver el actual a un punto anterior. **Reemplaza todo lo
que haya**: base de datos, soportes y llaves.

1. **Servidor nuevo:** haga los pasos 1 a 7 (con `crear-secretos.sh` se generan contraseñas nuevas de PostgreSQL, y está bien
   así). Sáltese el 8: el administrador viene en el respaldo.
2. Traiga el respaldo. Puede ser el más reciente de `/var/backups/logistica` o uno del remoto:

   ```bash
   sudo rclone lsf m365:Respaldos/logistica/diarias
   sudo rclone copy m365:Respaldos/logistica/diarias/logistica-<fecha>.tar.age /tmp/
   ```

3. Traiga la llave **privada** solo para esto (desde la memoria USB o el gestor), a un archivo con permisos 600:
   `nano /tmp/llave.key && chmod 600 /tmp/llave.key`.
4. Restaure:

   ```bash
   sudo ./respaldo/restaurar.sh /tmp/logistica-<fecha>.tar.age --identidad /tmp/llave.key
   ```

   Antes de tocar nada, verifica el SHA-256 de cada parte del respaldo y pide que escriba `RESTAURAR`. Luego detiene el panel,
   recrea la base, llena los volúmenes, vuelve a fijar los permisos de `logistica_app` y levanta todo.
5. **Borre la llave privada** del servidor: `shred -u /tmp/llave.key`.
6. Compruebe: entre con un usuario existente (su 2FA debe seguir funcionando), abra un viaje aprobado y descargue su expediente.

## Rotar claves y contraseñas

Siga SECURITY.md §3. En este servidor, cada valor nuevo se pone con `sudo ./poner-secreto.sh <nombre>`, seguido de
`dc up -d --force-recreate --wait api`. Las contraseñas de PostgreSQL además se cambian dentro de la base con `ALTER ROLE`, como
explica ese documento.

---

## Lista final de verificación

Desde **su computador** (no desde el servidor), con `D=<DOMINIO>` e `IP=<IP>`:

- [ ] **HTTPS válido.** `curl -sSI https://$D | head -1` responde `HTTP/2 200` sin `-k`, y el navegador muestra el candado. En
      `https://www.ssllabs.com/ssltest/` la nota es A o superior.
- [ ] **HTTP redirige.** `curl -sI http://$D | grep -i location` → `https://<DOMINIO>/`.
- [ ] **Encabezados del panel.** `curl -sSI https://$D` muestra `content-security-policy` (la de SECURITY.md §4),
      `strict-transport-security`, `x-content-type-options: nosniff`, `x-frame-options: DENY`, `referrer-policy: no-referrer`
      y `permissions-policy`. **No** muestra `server`.
- [ ] **La API conserva su CSP.** `curl -sSI https://$D/api/auth/antiforgery` muestra `content-security-policy: default-src
      'none'; frame-ancestors 'none'; ...` y `cache-control: no-store`.
- [ ] **PostgreSQL y la API no se ven desde afuera.** `nc -zv -w5 $IP 5432` y `nc -zv -w5 $IP 8080` fallan (timeout o
      rechazo). Solo responden 22, 80 y 443. En el servidor, `sudo ufw status` lo confirma.
- [ ] **Root sin SSH.** `ssh root@$IP` es rechazado. `ssh -o PubkeyAuthentication=no despliegue@$IP` también.
- [ ] **Login + 2FA.** El administrador entra con contraseña y código. Un código viejo no sirve dos veces.
- [ ] **Subir una planilla de prueba.** En *Viajes*, cargue la foto de una planilla de prueba (sin datos reales). La lectura de
      Azure debe llenar los campos. Si falla, revise `AZURE_*` y `dc logs api`.
- [ ] **Expediente PDF.** Apruebe un viaje de prueba y descargue su expediente: abre, tiene tildes bien escritas y las
      miniaturas de los soportes. Después, borre o anule los datos de prueba según el procedimiento de la empresa.
- [ ] **Respaldo de esa noche.** Al día siguiente: `journalctl -u logistica-respaldo --since yesterday` termina en "Respaldo
      terminado", y en el destino remoto hay un `logistica-<fecha>.tar.age`. Baje uno a su computador y compruebe que está
      cifrado: `age -d -i logistica-respaldos.key logistica-<fecha>.tar.age | tar -t` lista `bd.dump`, `almacen.tar` y
      `dp-claves.tar`, y sin la llave no abre.
- [ ] **Restauración probada.** Al menos una vez, y luego cada 6 meses, restaure un respaldo en un servidor de prueba (o en local
      con `infra/produccion/pruebas/`) para confirmar que la llave privada guardada sí sirve.

---

## Problemas frecuentes

| Síntoma | Qué mirar |
| --- | --- |
| Caddy no saca el certificado | `dc logs caddy`. El DNS debe apuntar a la IP (`nslookup`) y los puertos 80/443 deben estar abiertos (también en el firewall del panel de Contabo, si lo activó). Let's Encrypt limita los reintentos: arregle la causa antes de reiniciar muchas veces. |
| La API se reinicia sin parar | `dc logs api`. Casi siempre es un valor de ejemplo o vacío en `.env` o en un secreto: el mensaje dice cuál. |
| El primer administrador no puede entrar | `dc logs api \| grep -i inicial`. Si la contraseña fue rechazada, el usuario no se creó y la línea dice por qué (paso 8). |
| `400 Bad Request` en todo | `DOMINIO` en `.env` no coincide con el nombre que se usa en el navegador (la API solo acepta ese `Host`). |
| Las IP del log de auditoría son todas iguales | `CADDY_IP` no coincide con la IP que tiene Caddy en la red `frontal`. No cambie `RED_FRONTAL_SUBNET` ni `CADDY_IP` sin cambiar los dos. |
| `bind source path does not exist` al iniciar | Falta un archivo en `/etc/logistica/secretos`. Corra de nuevo `sudo ./crear-secretos.sh`: crea solo los que faltan. |
| Disco lleno | `df -h` y `docker system df`. Borre imágenes viejas (`docker image prune`) y revise `/var/backups/logistica`. |

Logs: `dc logs -f --since 10m api` (o `caddy`, `postgres`). Los de la API y de Caddy salen en JSON. Caddy no registra cookies,
`Authorization` ni el token XSRF.

---

## Pruebas en local

En `infra/produccion/pruebas/` está todo lo necesario para probar el despliegue en un computador con Docker (Linux, macOS o
Windows con WSL 2), con `DOMINIO=localhost`, el certificado interno de Caddy y secretos de prueba al azar. Nada toca el
servidor ni usa valores reales. Los datos quedan en `~/.logistica-prueba`.

```bash
bash infra/produccion/pruebas/levantar.sh               # construye, migra, levanta y activa un admin de prueba con 2FA
bash infra/produccion/pruebas/verificar-env.sh          # revisión del .env (sin Docker)
bash infra/produccion/pruebas/encabezados.sh            # encabezados de Caddy y de la API
bash infra/produccion/pruebas/arranque-ejemplo.sh       # la API se niega a arrancar con valores de ejemplo
bash infra/produccion/pruebas/sembrar-viaje.sh          # viaje con 2 soportes, aprobado, con su expediente PDF
bash infra/produccion/pruebas/respaldo-restauracion.sh  # respaldo cifrado, borrado total, restauración y comparación
bash infra/produccion/pruebas/bajar.sh --borrar         # baja todo y borra los volúmenes y ~/.logistica-prueba
```

El panel queda en `https://localhost:8443`. El navegador avisa del certificado: es el interno de Caddy. Los puertos son 8088 y
8443 para no chocar con otros proyectos (`PUERTO_HTTP` y `PUERTO_HTTPS` los cambian). El CI corre `verificar-env.sh`,
`levantar.sh`, `encabezados.sh` y `arranque-ejemplo.sh` en cada PR (job *Imágenes de producción*).
