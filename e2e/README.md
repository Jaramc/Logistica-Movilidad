# Pruebas de punta a punta (E2E)

Entorno aislado, todo en este equipo. Nunca habla con Microsoft 365 ni con Azure.

```bash
e2e/levantar.sh          # PostgreSQL e2e (127.0.0.1:5433) + backend E2E + vite preview
e2e/bajar.sh             # lo apaga todo y borra e2e/.estado
```

| Pieza | Dónde | Notas |
|---|---|---|
| PostgreSQL | `127.0.0.1:5433`, base `logistica_e2e` | perfil `e2e` de `docker-compose.yml`, datos en tmpfs |
| Backend | `http://127.0.0.1:5199` | `ASPNETCORE_ENVIRONMENT=E2E`, `LogisticaBackend/appsettings.E2E.json` |
| Frontend | `https://localhost:4173` | `vite preview` del build, certificado autofirmado de cada corrida, reenvía `/api` |
| Secreto | `e2e/.estado/entorno` | `LOGISTICA_E2E_SECRETO`, nuevo en cada corrida (ignorado por git) |

En el entorno E2E el backend usa el falso de SharePoint en memoria y un falso de Azure Document
Intelligence. Los servicios de OCR son los reales; el falso reconoce el archivo por su SHA-256 y responde con su
fixture de `LogisticaBackend.Tests/Fixtures`. Además, un reloj que se puede adelantar.
Las tareas en segundo plano no corren solas: se disparan desde las pruebas.

## Controlador de soporte `/api/_e2e`

Solo existe con `ASPNETCORE_ENVIRONMENT=E2E` (exacto) y exige el encabezado `X-E2E-Secreto`; si no, responde 404.
La app no arranca si lo encuentra activo en otro entorno. Tampoco arranca si la base no es local y `*_e2e`,
si `SharePoint:Habilitado` es `true` o si el almacén no está en una carpeta `e2e`.

| Método y ruta | Qué hace |
|---|---|
| `POST reiniciar` `{ "semilla": "minima" \| "vacia" }` | Borra y migra la base, vacía el almacén y el sitio, pone el reloj en cero y siembra. Devuelve usuarios (con contraseña y clave TOTP generadas), conductores y vehículos |
| `POST sitio/{lista}` `{ autor, campos }` | Crea un elemento como el conductor `autor` (Entra object id). `lista`: `Perfiles`, `Viajes`, `Soportes`, `Reportes`, `Placas`. Los nombres de campo distinguen mayúsculas (`PlacaLookupId`, `Listo`…) |
| `PATCH sitio/{lista}/{id}` `{ autor, campos }` | Edita campos (marcar `Listo`, `EstadoApp = EnviadoARevision`…); `autor` puede ser otro conductor |
| `POST sitio/{lista}/{id}/adjuntos` `{ nombre, archivo \| base64, autor? }` | Adjunta un archivo del catálogo o cualquier contenido |
| `GET sitio/{lista}/{id}`, `GET sitio/placas`, `GET sitio/escrituras` | Lo que ve el conductor y lo que publicó el backend |
| `POST sincronizar` · `POST tarea-diaria` · `POST expedientes-pendientes` | Un ciclo de cada tarea en segundo plano |
| `GET reloj` · `POST reloj` `{ "avanzar": "31.00:00:00" }` o `{ "desfase": "00:00:00" }` | Reloj de toda la app. Al adelantarlo vencen las sesiones: el TOTP se calcula con `ahora` |
| `GET archivos` · `GET archivos/{nombre}` | Archivos ficticios: `planilla_01.jpg`, `factura_qr_01.jpg`, `peaje_01.jpg`, `recibo_01.jpg`, `desconocido_01.jpg` |

## Límites de inicio de sesión y Bloque 4

`appsettings.E2E.json` sube `LimitePeticiones:LoginPorIp` y `LoginPorUsuario` a 1000, porque todas las pruebas
inician sesión desde la misma IP. Por eso el resto de la suite no dice nada sobre esos límites.
El bloqueo de cuenta de Identity no cambia.

**El Bloque 4 debe probar el bloqueo de cuenta y el límite de peticiones con los valores de producción.** Para eso
arranca su propio backend con la configuración de producción para esos límites, o reinicia el backend E2E con ellos;
por ejemplo, `LimitePeticiones__LoginPorIp=5` y `LimitePeticiones__LoginPorUsuario=5` (los valores por defecto de
`LimitePeticionesOptions`). Pasar con los límites de E2E no prueba nada.

## Playwright (`e2e/`)

```bash
cd e2e && npm ci && npx playwright install chromium webkit
npm run e2e            # todo, una corrida por proyecto; si el entorno no está levantado, lo levanta y lo apaga al final
npm run e2e:feliz      # pruebas/feliz (por proyecto)
npm run e2e:ataque     # pruebas/ataque (por proyecto)
npm run e2e:chromium-laptop            # un solo proyecto (el entorno debe estar levantado o lo levanta)
npm run e2e:webkit-laptop              # WebKit: cada tamaño en dos partes, una tras otra
npm run e2e:webkit-laptop:2            # solo la segunda parte
E2E_NAVEGADORES=chromium npm run e2e   # solo Chromium, como el CI
```

- Proyectos: Chromium y WebKit, cada uno a 1440×900 y a 1280×720. Un solo worker: todos comparten la base.
  Las pruebas con la etiqueta `@api` no usan el navegador: corren una vez, en el proyecto `api` (`npm run e2e:api`).
- Cada archivo empieza con la base reiniciada y la semilla mínima (fixture automático `semilla`).
- `test.use({ rol: 'revisor' })` hace que `page` tenga la sesión de ese rol. La primera vez se inicia sesión por la
  interfaz, con el TOTP calculado con `otplib` a la hora del servidor, y se guarda el `storageState` hasta que
  termina el archivo. `abrirSesion(rol)` abre otra persona en otro contexto. Después de cerrar sesión o de
  adelantar el reloj, llame a `olvidarSesiones()`.
- `conductor(n)` actúa como el conductor n de la semilla sobre el falso de SharePoint: `crearPerfil`, `abrirViaje`,
  `subirSoporte`, `marcarListo`, `enviarARevision`, `crearReporte` y `editar`. `api` es el cliente de `/api/_e2e`.
- Guardias automáticos: la prueba falla si se abre un dialog, si hay un error de consola o una excepción sin manejar,
  o si la API responde 5xx. Los "Failed to load resource" con 4xx no cuentan: el navegador los escribe aunque la app
  maneje la respuesta.
- Trazas, capturas y video solo al fallar (`test-results/`).
- Los `confirm` y `prompt` que la app abre a propósito se declaran con
  `guardias.esperarDialogo('prompt', /Motivo/, 'texto')`. Cualquier otro dialog sigue haciendo fallar la prueba.
- Montos: use `llenarMonto(campo, valor)` (`soporte/panel.ts`), no `fill()`. El `MoneyInput` cambia el texto al
  recibir el foco y `fill()` puede dejar el valor pegado al anterior (hallazgo H05).
- `ApiPanel` llama a la API con la sesión de la página y el token CSRF: para verificar lo que quedó guardado.
- Sin contraseñas escritas en las pruebas, ni siquiera falsas: use `claveAlAzar()` (`soporte/claves.ts`) o las de la
  semilla. gitleaks revisa todo el historial.
- Hallazgos: cada prueba de un hallazgo llama a `test.fail()` justo antes de la comprobación del hallazgo, nunca al
  principio: así un fallo de la preparación cuenta como fallo de verdad. `E2E_VER_HALLAZGOS=1` quita esas marcas para
  ver por qué falla cada uno.
- `test.use({ semillaPorPrueba: true })` reinicia la base antes de cada prueba del archivo (no solo al empezarlo):
  para pruebas que dejan estado que choca con la siguiente, como viajes abiertos o cuentas bloqueadas.
- **WebKit necesita la pantalla del Mac desbloqueada.** Con la pantalla bloqueada, los clics de WebKit fallan con
  "`<html>` intercepts pointer events" aunque la página esté bien. Si la pantalla se suspende, también Chromium
  pierde la red (`net::ERR_NETWORK_IO_SUSPENDED`) y la corrida se cuelga. Por eso `npm run e2e` y todos los
  `e2e:*` de un proyecto corren, en macOS, con `caffeinate -dis`: `-d` mantiene la pantalla encendida, `-i`
  impide el reposo por inactividad y `-s` el reposo del sistema (solo con el cargador conectado). Con la tapa
  cerrada el Mac se duerme igual: corre las E2E con la tapa abierta y, mejor, con el cargador.
- Cada corrida (un proyecto, o una parte de WebKit) se corta a los 4,5 minutos (`globalTimeout`; 12 en el CI).

## CI

El job `e2e` de `.github/workflows/ci.yml` corre en cada PR, solo con Chromium: un job por proyecto (`api`,
`chromium-escritorio` y `chromium-laptop`), cada uno con 20 minutos de límite. PostgreSQL es un servicio del job:
`levantar.sh` lo usa si recibe `E2E_CONTENEDOR_POSTGRES` (el id del contenedor) y `E2E_POSTGRES_PASSWORD`.
Si algo falla, las trazas, capturas y videos quedan 7 días como artefacto `e2e-<proyecto>`. WebKit solo se corre en local.
