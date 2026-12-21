# Reporte: app web de los conductores (y carga desde la oficina)

Fecha: 21 de diciembre de 2026. **No se desplegó nada en producción.**

## 1. Lo que se fusionó

| PR | Qué trae | CI |
|---|---|---|
| [#57](https://github.com/Jaramc/Logistica-Movilidad/pull/57) `feat/carga-desde-oficina` (requisito) | Carga de viajes y soportes desde la oficina | Verde, fusionado (`cafbd2c`) |
| [#59](https://github.com/Jaramc/Logistica-Movilidad/pull/59) `feat/conductores-auth-api` (A) | Backend: rol Conductor, sesión aparte, acceso con código, API `/api/conductor/*` | Verde, fusionado (`cb27976`) |
| [#60](https://github.com/Jaramc/Logistica-Movilidad/pull/60) `feat/conductores-pwa` (B) | La PWA en `/conductor/`: pantallas, cámara, cola sin señal; E2E en Pixel 7 e iPhone 14 | Verde, fusionado (`50b810e`) |
| [#61](https://github.com/Jaramc/Logistica-Movilidad/pull/61) `feat/conductores-acceso-panel` (C) | Panel: columna y botones de acceso, canal del soporte; docs | Ver el PR (este reporte va en él) |

Antes de cada push se corrieron en local los mismos pasos de `ci.yml`:

- backend en Release con `-warnaserror` y la suite completa (1080 pruebas en el PR C);
- revisión de migraciones pendientes;
- frontend: typecheck, lint (0 avisos), pruebas, build y `npm audit --audit-level=high`;
- typecheck de las E2E;
- E2E de los proyectos `api`, `chromium-escritorio`, `chromium-laptop`, `chromium-pixel7` y `webkit-iphone14`, uno por uno.

En el CI del PR A, la E2E **H30** (una planilla de 10 MB debe responder 413) se agotó dos veces por tiempo, y pasó al
reintentar. No es de este trabajo: la misma prueba se agota de vez en cuando en ramas de dependabot que no tocan nada
de esto. El servidor responde 400 y cierra la conexión antes de leer todo el cuerpo, y a veces el cliente queda colgado.
Queda como pendiente (sección 3).

## 2. Qué se hizo, por PR

### A: backend (#59)

- **Rol `Conductor`**, fuera de `Roles.Todos`: no entra a ninguna política del panel.
- **Sesión aparte**:
  - cookie `__Host-logistica-conductor`, 30 días deslizantes, revocable en `sesiones_usuario`;
  - `UseSesionConductor` reemplaza al usuario solo en `/api/conductor/*`.
- **Acceso**: `POST` y `DELETE /api/conductores/{id}/acceso`, solo Administrador.
  - El código temporal tiene 8 caracteres, sirve una sola vez, vence a las 72 h y se guarda como hash.
  - Restablecer y quitar cierran las sesiones del celular.
  - Desactivar al conductor también le quita el acceso.
- **Ingreso**:
  - cédula y clave, con mensaje único y bloqueo de 15 min tras 5 fallos;
  - límites por IP y por cédula;
  - cambio de clave obligatorio con el código;
  - autorización de datos (Ley 1581) con versión.
- **API del conductor**:
  - perfil y saldo;
  - viajes (listar, detalle, abrir, avisar que terminó, liquidación en PDF);
  - gastos (multipart con fotos e `Idempotency-Key`);
  - novedades.
  - Todo filtra por el conductor de la sesión, y lo de otro responde 404.
- **Gastos**:
  - entran como `Soporte` con `Origen = AppConductor` y sin `sp_item_id`;
  - pasan por el mismo `RecepcionArchivosSoporte` (tipo real, megapíxeles, SHA-256, snapshot), el mismo lector y las mismas alertas.
- **Pruebas**:
  - `AppConductoresIntegracionTests` y `AppConductoresUnitTests`, con el recorrido por reflexión de todos los endpoints en las dos direcciones;
  - E2E de permisos, fuzz y autenticación con las rutas nuevas.

### B: PWA (#60)

- La ruta `/conductor/*` carga en diferido su propio paquete (48 kB). El celular **no baja el panel** (345 kB) y el panel no baja la app; una E2E lo revisa.
- `vite-plugin-pwa` 2.0.0 (**MIT**), con Workbox 7.4 (**MIT**):
  - manifest "Viajes Conductores", `scope` y `start_url` `/conductor/`, `standalone`;
  - el service worker precarga solo los archivos de la app y **nunca guarda `/api`**.
- Las pantallas pedidas, todas de tú:
  - Ingresar, Crea tu clave (los requisitos se ponen en verde), Autorización de datos;
  - Inicio, Abrir viaje, Agregar gasto, Mis viajes y Detalle;
  - Reportar novedad, Mi perfil.
- Valores con puntos de miles mientras se escribe.
- Foto con vista previa, "Repetir" y "Quitar", desde la cámara (`capture="environment"`) o la galería.
- **Cola sin señal** en IndexedDB:
  - cada envío tiene su `Idempotency-Key`;
  - se reintenta al volver la señal, al abrir la app y cada minuto;
  - la app muestra "N gastos pendientes por enviar", con "Reintentar ahora";
  - al cerrar sesión avisa y borra los pendientes.
- Abrir viaje necesita señal, y la pantalla lo dice.
- **Pruebas**:
  - unitarias de la cola, las rutas, la clave, el HEIC y el formato en vivo;
  - E2E en **Pixel 7 (Chromium)** e **iPhone 14 (WebKit)**: primer ingreso → viaje → gasto con foto → Mis viajes; sin señal → cola → vuelve la señal → llega una sola vez; IDOR por URL → "No encontrado"; el conductor no entra al panel.
  - El CI ahora corre esos dos proyectos.

### C: panel y documentación (#61)

- **Conductores**, solo Administrador:
  - columna "Acceso a la app" (Sin acceso / Pendiente de primer ingreso / Activo con el último ingreso / Bloqueado);
  - "Crear acceso" y "Restablecer acceso" abren un diálogo con el código en grande, "Copiar código", "Copiar mensaje" (texto para WhatsApp) y el aviso de que no se vuelve a mostrar;
  - "Quitar acceso" pide confirmación.
- **Revisión de soportes**: cada soporte dice "App del conductor", "Cargado por la oficina · canal" o "SharePoint (antiguo)", y el filtro tiene las tres opciones.
- En la app, el detalle del viaje dice qué gastos **cargó la oficina**.
- Documentación:
  - `docs/app-conductores.md`;
  - `SECURITY.md`, sección 5: el modelo de sesión del conductor;
  - `docs/despliegue.md`: migración, variables y "no hay secreto nuevo".

## 3. Decisiones distintas del pedido, y pendientes

| Tema | Qué se hizo | Por qué |
|---|---|---|
| **Fotos HEIC** | Se rechazan con un mensaje que dice qué hacer (tomar la foto con el botón de la app, o "Más compatible" en el iPhone) | Convertirlas necesita libheif, que es **LGPL-3.0** (no permitida), y el pedido dice rechazarlas si no hay un convertidor permitido. El iPhone entrega JPEG cuando la foto se toma desde el `<input capture>`. |
| **Campo "¿Qué te dieron?"** (factura electrónica, POS, tiquete de peaje, recibo informal…) | Se agregó a Agregar gasto | El soporte necesita su `Tipo` para el lector y las alertas (por ejemplo, A12 en recibos informales). Viene sugerido según la categoría. |
| **"Ya terminé este viaje"** | Solo en los viajes que el conductor abrió en la app; en los de la oficina responde 409 | En los viajes de la oficina, quien decide cuándo se revisa es la oficina (planilla o "Liquidar con soportes"). |
| **Token CSRF** | Cookie propia `XSRF-TOKEN-CONDUCTOR`, con el mismo encabezado | Con una sola cookie, abrir el panel y la app en el mismo navegador hacía que un token pisara al otro. |
| **SharePoint** | Lo que llega por la app no se publica en SharePoint (`sp_item_id` vacío) | La app reemplaza a Power Apps; publicarlo duplicaría cada gasto en la lista vieja. |
| **Service worker en las E2E** | Chromium no lo registra con el certificado autofirmado del entorno E2E, y las pruebas ignoran solo ese mensaje de la consola. WebKit sí lo registra, y la prueba sin señal pasa con él activo | En producción, Caddy usa un certificado real. |
| **Ícono** | Genérico (un camión blanco sobre azul) | No hay logo en el repo. Se reemplaza con los `conductor-icono-*.png` de `LogisticaFrontend/public/`. |
| **`npm audit`** | 4 avisos **moderados** de `glob` y `minimatch` dentro de `workbox-build` | Solo se usan al compilar y no llegan al navegador. El `--audit-level=high` del CI pasa. `npm audit fix --force` bajaría a una versión del plugin que no soporta Vite 8. |
| **Autorización de datos** | Texto en `LogisticaBackend/Recursos/consentimiento-conductor.md`, marcado **PENDIENTE DE REVISIÓN POR LA EMPRESA** | Faltan la razón social, el NIT, el contacto y las finalidades exactas: eso lo define la empresa. Al aprobarlo, suba `ConsentimientoConductor.Version`. |
| **CSP y Caddyfile** | Sin cambios; `Permissions-Policy: camera=()` se mantiene | El `<input capture>` abre la cámara del sistema y no necesita `getUserMedia`. El manifest y el service worker son del mismo origen. |
| **E2E H30** (pendiente) | Sin cambio | Se agota de forma intermitente desde antes de este trabajo. Vale la pena una tarea aparte: que la API lea el cuerpo antes de responder, o que la prueba no espere la respuesta completa. |
| **Viajes de prueba** | No hay forma de borrar un viaje | Los registros no se borran por diseño. Vea la sección 5 para probar sin dejar basura. |

## 4. Cómo desplegar

Nada de esto pide un secreto nuevo ni variables nuevas en el `.env`. En el servidor:

```bash
cd /opt/logistica/infra/produccion
./actualizar.sh
```

El script hace el respaldo, construye las imágenes y aplica las dos migraciones nuevas, en orden:

1. `20261221213254_CargaDesdeOficina` (carga desde la oficina);
2. `20261221223008_AppConductores` (app de los conductores).

Ninguna borra datos. Si hay que volver atrás, siga "Volver atrás" en `docs/despliegue.md`, con
`./migrar.sh 20261221213254_CargaDesdeOficina` (deshace solo la app) o `./migrar.sh 20261212045849_FotoPerfil` (deshace
las dos).

Después de actualizar:

1. `dc ps`: todo "healthy".
2. Entre al panel → Conductores: debe aparecer la columna "Acceso a la app".
3. Abra `https://<dominio>/conductor/` en un celular: debe mostrar "Ingresar".

## 5. Cómo probarla en un celular

Use un conductor **inventado**. Por ejemplo: nombre `CONDUCTOR PRUEBA APP`, cédula `1000009999`, placa `ZZZ999`.

1. En el panel, cree el vehículo `ZZZ999` y el conductor de prueba (Conductores → Crear conductor).
2. En su fila, toque **"Crear acceso"** y copie el código.
3. En el celular, abra `https://<dominio>/conductor/`.
   - **Android (Chrome):** menú → "Instalar app".
   - **iPhone (Safari):** Compartir → "Agregar a pantalla de inicio".
4. Entre con la cédula `1000009999` y el código. Cree una clave y acepte la autorización de datos.
5. Abra un viaje con la placa `ZZZ999` y agregue un gasto con la foto de un recibo **suyo**, no de un conductor.
6. Pruebe sin señal: active el modo avión, agregue otro gasto (aparece "1 gasto pendiente por enviar"), quite el modo avión y vea que se envía solo.
7. En el panel, el viaje aparece con sus soportes marcados "App del conductor".
8. Al terminar:
   - rechace los soportes con el motivo "Prueba";
   - toque **"Quitar acceso"** y desactive al conductor y al vehículo de prueba.
   - El viaje queda en la base (no se borran viajes) con el conductor inactivo: no entra en la cuenta de nadie real.

Sin desplegar, la app se puede ver en el computador: levante el entorno local (`e2e/levantar.sh`), abra
`https://localhost:4173/conductor/` en Chrome y active el modo celular de las herramientas de desarrollo. El entorno
local solo escucha en `localhost`, así que un celular de verdad no llega a él.

## 6. Resumen de CARGA_OFICINA (#57)

**Qué hace.** La oficina abre viajes y carga los soportes que el conductor mandó por WhatsApp, correo o en papel.
Pasan por los mismos controles que los de la app: tipo real, tamaño y megapíxeles, nombre por SHA-256, snapshot, QR de
la DIAN, Azure, duplicados contra todo el sistema y todas las alertas.

- **Backend**:
  - migración `CargaDesdeOficina` (origen, canal de recepción, quién cargó, borrado, `canal_creacion` del viaje);
  - abrir viaje con modo de liquidación (planilla o soportes) y anticipo inicial;
  - `POST /api/viajes/{id}/soportes`: Revisor y Administrador, de 1 a 4 archivos JPEG, PNG, WebP o PDF, con idempotencia;
  - corregir y borrar antes de leer;
  - **quien carga no acepta** (con una excepción configurable que exige justificación);
  - alerta **A18** informativa;
  - QR en WebP y en PDF escaneados (hasta 5 páginas);
  - `LecturaSoportesWorker`, que lee aunque SharePoint esté apagado.
- **Panel**:
  - abrir viaje con el modo de liquidación;
  - "Agregar soportes" con arrastrar y soltar, vista previa, "Unir con el anterior", valor con puntos de miles y reintento;
  - en la lista, la etiqueta "Cargado por la oficina · WhatsApp", filtros, y corregir o borrar.
- **Pruebas**:
  - `CargaOficinaIntegracionTests`, `MotorAlertasTests` (A18), `MigracionMarcasTests`, `SincronizacionSharePointIntegracionTests` y `LecturaSoportesUnitTests`;
  - pruebas del panel (`AgregarSoportes`, `validacionCarga`, `SoportesViaje`, `ViajesPage`);
  - E2E `carga-oficina.spec.ts`: abrir el viaje → 3 fotos → lectura y A18 → otra persona acepta → aprobar → saldo, perfil y expediente.
- **Librería para PDF**: **PDFtoImage 6.1.0 (MIT)**, sobre PDFium (Apache-2.0) y SkiaSharp (MIT), verificadas en el `.nuspec`. PDFsharp sigue fijo en 6.2.4. Nada AGPL.
- **Lo que ve el conductor**:
  - en la app nueva, el detalle del viaje dice "Lo cargó la oficina" en esos gastos, con su estado y el motivo si se rechazó;
  - el perfil muestra los viajes y soportes de la oficina;
  - el expediente (y su PDF) marca "cargado por la oficina · canal";
  - si intenta abrir en la app un viaje que la oficina ya abrió, recibe un mensaje claro.
- **Despliegue**: va en el mismo `./actualizar.sh` (migración `20261221213254_CargaDesdeOficina`). Las variables son opcionales y tienen valor por defecto: `Lectura__WorkerActivo`, `Lectura__Intervalo`, `LimitePeticiones__CargaSoportesPorUsuario` y `Seguridad__PermitirAprobarLoCargado`. Caddy y la CSP no cambian.
