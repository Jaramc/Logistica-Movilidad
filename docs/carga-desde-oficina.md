# Carga de viajes y soportes desde la oficina

Muchos conductores no usan la app: mandan las fotos de los recibos por WhatsApp, por correo o en papel. Con esto,
un Revisor o un Administrador abre el viaje desde el panel y carga esos soportes. **No es un atajo**: los soportes
que carga la oficina pasan por los mismos controles que los de la app.

## Qué cambia

### Abrir viaje

- El formulario pregunta **cómo se liquida el viaje**:
  - **Con la planilla**: igual que antes, y es lo que viene marcado.
  - **Con los soportes**: la oficina carga las fotos o los PDF.
- **Anticipo inicial** (opcional): se guarda como traslado, con su medio (transferencia, efectivo o giro), en la misma transacción.
- El viaje queda con `canal_creacion = Panel` y en el detalle se ve la marca **"Creado por la oficina"**. Los viajes que llegan de la app quedan como `AppConductor`.
- Un viaje con planilla que todavía no tiene planilla revisada se puede pasar a soportes con el botón **"Liquidar con soportes"** (`POST /api/viajes/{id}/liquidar-con-soportes`). El cambio se audita (`ViajeLiquidaConSoportes`).

### Agregar soportes (`POST /api/viajes/{viajeId}/soportes`)

- **Quién**: solo Revisor y Administrador.
- **Protecciones del envío**:
  - límite de peticiones propio (`LimitePeticiones:CargaSoportesPorUsuario`, 30 por ventana);
  - `Idempotency-Key`: reenviar el mismo formulario no crea dos soportes.
- **Archivos**: de 1 a 4 por soporte (por ejemplo, frente y respaldo), o un PDF escaneado.
  - Formatos: JPEG, PNG, WebP y PDF. El tipo se decide por el contenido, nunca por la extensión.
  - Tamaño: hasta 15 MB por archivo y 19 MB entre todos (Caddy corta en 20 MB).
  - Megapíxeles: el mismo tope que las fotos de la app.
  - Cada archivo se guarda con su SHA-256 como nombre.
- **Viaje cerrado o en planilla**: si el viaje está Aprobado o Saldado, responde 409 con "El viaje ya fue aprobado y no recibe más soportes.". También responde 409 si el viaje se liquida con planilla.
- **Lectura**:
  - El soporte guarda un `snapshot_original` con el mismo formato que los de la app (campos y SHA-256 de los adjuntos).
  - Entra a la **misma cola de lectura**: QR de la DIAN y Azure.
  - En los PDF, el QR se busca rasterizando como máximo **5 páginas**.
- **Duplicados**: se compara contra **todo el sistema** (A04 y A05), sin importar si el soporte vino de la app o de la oficina. Lo que la oficina borró antes de leerlo no cuenta.
- **Alerta A18 "Cargado por la oficina"**:
  - Es amarilla e informativa.
  - Dice el canal, quién lo cargó y cuándo.
  - No impide aprobar.
- **Fecha y EXIF**: las fotos de WhatsApp llegan sin EXIF y no se inventa una hora de captura.
  - Ninguna alerta usa la hora de captura.
  - Si no se leyó la fecha de la factura y la oficina escribió una **fecha aproximada** fuera del viaje, A06 lo dice con esas palabras.
- **Corregir y borrar** (`PUT /api/soportes/{id}/carga`, `POST /api/soportes/{id}/borrar`):
  - Solo mientras el soporte no se ha leído, y solo quien lo cargó o un Administrador.
  - Corregir no cambia el snapshot original.
  - Borrar no elimina nada: el soporte queda rechazado y marcado como borrado. Sus archivos son de solo inserción.
  - Las dos acciones quedan en la auditoría.

### Separación de funciones

- Quien cargó un soporte **no puede aceptarlo**. El botón Aceptar le aparece deshabilitado y el servidor responde 409.
- Si la empresa tiene un solo administrador, puede activar `Seguridad__PermitirAprobarLoCargado=true`.
  - Con eso, aceptar lo que uno mismo cargó pide una **justificación escrita**.
  - La justificación queda en la auditoría (`SoporteAceptadoPorQuienLoCargo`).
- Por defecto está en `false`.

### Lectura sin SharePoint

Antes, los soportes solo se leían dentro del ciclo de SharePoint. Ahora hay un worker propio, `LecturaSoportesWorker`:

- Cada `Lectura__Intervalo` (30 s) lee lo pendiente.
- Usa el mismo bloqueo que el ciclo de SharePoint, así que los dos nunca leen a la vez.
- Se apaga con `Lectura__WorkerActivo=false`. En las pruebas y en E2E está apagado; allí la lectura la dispara `/api/_e2e/sincronizar`.

### Lo que ve el conductor

- **Perfil** (`UltimosMovimientos` en SharePoint, el mismo campo que ya ve):
  - Primero, los viajes que la oficina le tiene abiertos: "Viaje TST001 Medellín → Bogotá abierto por la oficina".
  - Después, los últimos 10 soportes que cargó la oficina: "18/12/2026 · Cargado por la oficina · WhatsApp · $45.000 · Aceptado $45.000".
  - Al final, sus movimientos. Los de viajes de la oficina terminan en "· viaje de la oficina".
- **Expediente**:
  - El JSON pasa a la versión 2 de formato y agrega `origen`, `canalRecepcion`, `cargadoPor` y `cargadoEn` en cada soporte.
  - En el PDF, el tipo dice "(cargado por la oficina · WhatsApp)".
  - Los expedientes ya guardados siguen verificando, porque se verifican con su propio JSON.
- **Si intenta abrir en la app un viaje que la oficina ya abrió**, ve en el mensaje del sistema: "La oficina ya tiene abierto tu viaje TST001 Medellín → Bogotá. Envía tus soportes a la oficina o pide que lo cierren.". El outbox no se atasca.

### Movi

- Movi explica la alerta A18 y la separación de funciones.
- Con `preparar_carga_soportes` revisa si el viaje puede recibir soportes y dice los pasos en el panel.
- **Nunca sube archivos ni acepta**: si quien pregunta cargó el soporte, no le prepara la aceptación.

## Opción: publicar lo de la oficina en listas de SharePoint

Hoy lo que carga la oficina **no crea elementos** en las listas Viajes ni Soportes de SharePoint. El conductor lo ve
en su perfil, que es un solo campo de texto. Así se evita escribir en listas que el conductor edita y cuyos
permisos son por elemento.

Si más adelante se quiere que lo vea como elementos, hay dos caminos:

1. **Crear el elemento en la lista del conductor** (Viajes o Soportes).
   - Lo crea la aplicación, con la cuenta de servicio, y le pone permisos solo para el conductor.
   - Hay que marcarlo de solo lectura para la app: campo `CreadoPorOficina` y regla en Power Apps. Si no, el conductor podría editarlo y el sincronizador lo leería como un cambio suyo.
   - El `sp_item_id` que devuelva se guardaría en `viajes` o `soportes`. El índice único filtrado ya lo permite.
2. **Una lista aparte, `SoportesOficina`**, de solo lectura para los conductores y con permisos por elemento.
   - Es lo más limpio: el sincronizador no la lee y no hay riesgo de que una edición del conductor se tome como suya.
   - Requiere que la app la muestre en otra pantalla.

Las dos necesitan permisos de escritura de la cuenta de servicio sobre esas listas, y un cambio en la app de Power
Apps. No se implementó: hay que decidir antes cuál de las dos opciones se quiere.

## Librería para PDF

Para buscar el QR dentro de un PDF escaneado se usa **PDFtoImage 6.1.0**:

| Componente | Licencia |
|---|---|
| PDFtoImage | MIT |
| PDFium (`bblanchon.PDFium.*` 160.0.8193) | Apache-2.0 |
| SkiaSharp | MIT |

- PDFium trae binarios para linux-x64, linux-musl-x64, macOS y Windows.
- Se verificó en el `.nuspec` de cada paquete.
- SkiaSharp sube de 4.156.1 a 4.159.0, que es la versión que pide PDFtoImage.
- PDFsharp sigue fijo en 6.2.4 (la última versión MIT).

## Despliegue

1. Migración `20261221213254_CargaDesdeOficina`.
   - Agrega las columnas, las restricciones y el índice único filtrado.
   - Marca como `AppConductor` los viajes que tienen `sp_item_id`.
   - El `Down` falla a propósito si ya hay soportes cargados por la oficina, porque `sp_item_id` volvería a ser obligatorio.
2. Variables nuevas, opcionales y con valores por defecto: `Lectura__WorkerActivo`, `Lectura__Intervalo`, `LimitePeticiones__CargaSoportesPorUsuario` y `Seguridad__PermitirAprobarLoCargado`.
3. Caddy no cambia: el tope de 20 MB y la CSP quedan igual.
