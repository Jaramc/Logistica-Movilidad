# Fase 3: conciliación, alertas antifraude, semáforo y expediente

Rama: `feat/fase3-conciliacion` (desde `main` en `85d29ba`, con la Fase 2 fusionada).

Principio: **el soporte manda, la planilla se compara.** En los viajes que llegan de la app el saldo lo calcula el sistema con los soportes aceptados; lo escrito en la planilla queda como "declarado". Cada diferencia genera una alerta que una persona decide. Convención de signo: positivo = la empresa le debe al conductor.

## Bloques hechos

| Bloque | Commit | Qué quedó |
| --- | --- | --- |
| 1. Modo de liquidación y conciliación | `7907e17` | `Viaje.ModoLiquidacion` (`Planilla` para el panel y los viajes existentes, `Soportes` para los de la app). `ConciliacionViaje.Calcular` (función pura), justificaciones sin soporte (se anulan, nunca se borran), `GET /api/viajes/{id}/conciliacion`, cierre con el saldo calculado, `SaldoEstimado` publicado con la misma conciliación y categoría corregida al aceptar un soporte. |
| 2a. Alertas: entidad, reevaluador y reglas de estado | `d95da9d` | `AlertaViaje` (única por viaje y clave), `MotorAlertas.Evaluar` (función pura), `ReevaluadorAlertas` y las reglas A01, A02, A03, A06, A09, A12, A14 y A15. |
| 2b. Duplicados, foto casi idéntica, comprador y QR contra lo impreso | `26d7bc9` | A04 (CUFE, NIT + número o misma foto en cualquier viaje), A05 (dHash de 64 bits en `SoporteArchivo.PHash`), A07 (comprador de la factura) y A08 (lectura doble QR + Azure). |
| 2c. A13, tarea diaria y marcas a alertas | `1d70369` | A13 con la tarea diaria y en cada movimiento de la cuenta; A16 y A17 nuevos; las marcas de la fase 2 pasan a alertas `Resuelta` y `soporte_marcas` se elimina en una migración aparte. |
| 3. Semáforo y aprobación | `e593d94` | `Viaje.Semaforo` guardado y recalculado por el reevaluador; `GET /api/viajes/{id}/alertas` y `POST …/alertas/{alertaId}/decidir`; aprobar en modo `Soportes` sin alertas abiertas y, en rojo, solo Administrador con justificación; bandeja con filtros por semáforo, estado, conductor, vehículo y fechas. |
| 4. Expediente del viaje | `8fff08a` | Al aprobar en modo `Soportes`: JSON canónico con su SHA-256 y PDF (PDFsharp/MigraDoc 6.2.4, MIT) en el almacén; reintentos si falla; `expediente.pdf`, `expediente.json` y `expediente/verificar`. |
| 5. Panel | `e9f61b2` | Bandeja con semáforo (texto e ícono, no solo color), alertas abiertas y filtros; pestañas Conciliación y Alertas en el detalle; aprobar con justificación en rojo; expediente (PDF, JSON y verificar). |
| 6. Punta a punta | `9a872a1` | `Fase3E2ETests`: los 7 pasos del documento con el falso de SharePoint, el falso de Azure y PostgreSQL real. |
| 7. Auditoría en la transacción | este commit | La auditoría va en la misma transacción que la operación en toda la app; aparte solo autenticación, soportes sospechosos, errores y descargas. |

## Configuración

| Clave | Por defecto | Uso |
| --- | --- | --- |
| `Liquidaciones:PorcentajeFlete` | `0.10` | Porcentaje del flete que se reconoce sin soporte. |
| `Liquidaciones:RedondeoPorcentaje` | `Abajo` | `Abajo` (697.680 → 697.600, como la planilla real) o `Cercano`. |
| `Alertas:UmbralRojo` | `50000` | A01 pasa a roja si una categoría o la suma de todas pasa de este valor. |
| `Alertas:DistanciaPHash` | `6` | A05: bits distintos como máximo entre dos fotos casi idénticas. |
| `Alertas:DiasPlazoPago` | `30` | A13: días que la partida del viaje aprobado puede seguir pendiente. |
| `Alertas:TareaDiariaActiva` | `true` | Corre la tarea diaria (al arrancar y cada 24 horas). Las pruebas la apagan. |
| `Expediente:ReintentosActivos` | `true` | Reintenta cada 10 minutos los expedientes pendientes. Las pruebas lo apagan. |
| `Lectura:CompararQrConAzure` | `true` | A08: leer también con Azure las facturas con QR. Cuesta una lectura de Azure más por factura. |
| `Empresa:Nit` | (user-secrets) | NIT de la empresa sin DV, para A07. Obligatorio en Production; sin él, A07 no se evalúa. En las pruebas, `900123456`. |

## Decisiones tomadas fuera del documento

### Conciliación (bloque 1)
- "Declarado" toma `TotalGastosDeclarado` de la planilla; si no se transcribió, la suma de los renglones.
- La fila PORCENTAJE muestra la regla en la columna "por regla"; si la planilla trae otro valor, la diferencia queda visible (A14).
- La categoría del soporte es la que eligió el conductor, normalizada a las canónicas (vacía = OTROS), salvo que la administración la corrija al aceptarlo. La del conductor nunca se sobrescribe; si la corregida es la misma, no se guarda corrección; aceptar de nuevo sin `categoria` conserva la que hubiera.
- Las justificaciones solo aplican en modo `Soportes` (si no, 422) y con el viaje sin aprobar (si no, 409). Cada una reescribe la fila del viaje para que dos simultáneas no pasen del tope. Anular exige motivo y libera el tope.
- **Saldo estimado publicado** (corrige lo que decía `docs/fase2-estado.md`): es el saldo calculado de la misma conciliación del cierre, contando además los soportes leídos sin revisar con su valor leído: soportes aceptados o leídos + porcentaje + justificado − traslados. El cierre solo cuenta los aceptados.
- La prueba de punta a punta de la Fase 2 cambió: su viaje es de la app y ahora se liquida con soportes (−129.300 en vez de 70.700).

### Alertas (bloque 2)
- Los viajes en modo `Planilla` no tienen alertas (si tenían abiertas, se resuelven).
- Se reevalúa en la misma transacción que el cambio: ingesta de viajes y soportes, lectura de soportes, aceptar y rechazar soporte, guardar planilla, traslados y justificaciones. La reevaluación bloquea la fila del viaje (`FOR UPDATE`) para que dos no choquen, y exige una transacción abierta.
- Las auditorías de las alertas (`AlertaResuelta`, `AlertaReabierta`) van en la misma transacción: si el cambio se revierte, su auditoría también. Para eso `IAuditoriaService.Crear` arma el registro sin guardarlo y el reevaluador lo agrega a su propio contexto (el `RegistrarAsync` de siempre usa otra conexión y no puede unirse a la transacción).
- `ValoresHash` es el SHA-256 de código, **nivel** y valores: si una alerta decidida cambia de amarilla a roja, vuelve a abrirse.
- Una alerta decidida que vuelve a abrirse pierde la decisión (`DecididaPor`, `DecididaEn`, `Comentario`); la decisión anterior queda en la auditoría `AlertaReabierta`. Una resuelta que vuelve a dispararse reutiliza la misma fila y se abre sin decisión, aunque los valores sean los mismos de cuando se decidió.
- Toda alerta cuya clave desaparece pasa a `Resuelta`, esté abierta o decidida; la decidida conserva `DecididaPor`, `DecididaEn` y `Comentario`.
- Semáforo (`SemaforoViaje.Calcular`, función pura; se guarda en el viaje en el bloque 3): ver la regla en "Semáforo y aprobación".
- A01 no mira la categoría PORCENTAJE (la cubre A14). Si la suma de las diferencias pasa del umbral, todas las A01 del viaje quedan rojas. "Pasa de" es estrictamente mayor: 50.000 exactos es amarilla.
- A02: diferencia = total escrito − (Σ soportes aceptados + porcentaje + Σ justificado), es decir, contra el calculado. Si queda en 0 no hay alerta: en junio, con los 50.000 justificados, A02 se resuelve.
- A03 usa como saldo anterior el saldo de la cuenta antes del cierre del viaje: el actual si no está aprobado, o el de justo antes de su `CierreViaje` si lo está.
- Las reglas de soportes (A06, A09, A12) no miran los soportes rechazados.
- A06 deja de depender de "hoy" en el hash: en un viaje abierto el fin es hoy, pero el hash solo usa la fecha de la factura y las del viaje.
- A15 es una alerta de **evento**: la crea la ingesta al rechazar un soporte de un viaje aprobado (una por elemento de SharePoint) y el reevaluador no la resuelve.
- Los textos de las alertas no llevan datos personales (A09 no muestra el NIT; se refiere al soporte por su número).

### Alertas entre viajes y lectura doble (bloque 2b)
- A04 y A05 comparan contra soportes **anteriores** (id menor) de cualquier viaje y conductor, también los rechazados: la alerta queda en el más reciente y el original no se marca. Un soporte con varias coincidencias tiene una sola A04 que las lista (CUFE, NIT y número de factura, foto), con el número del otro soporte y de su viaje, sin datos del otro conductor.
- A05 no cuenta dos fotos idénticas (mismo SHA-256, eso es A04) ni dos fotos del mismo soporte. La distancia se calcula en Postgres con `bit_count((a.phash # b.phash)::bit(64))`.
- El dHash se calcula al descargar cada JPEG o PNG en la ingesta: reducción intermedia a 512 px de ancho, escala de grises (luma), **promedio de área exacto** en cada una de las 9×8 celdas y comparación de vecinos con un **margen de 2 niveles de luma** (un bit es 1 solo si la celda es más clara que la de su derecha por más de 2). Se cambió en el bloque 6: la primera versión reducía directo a 9×8 con mipmaps, y al medirla con 300 fotos con fondo plano (como el papel), una de cada cuatro copias recomprimidas y reducidas quedaba a más de 6 bits (hasta 15), así que A05 no las veía. Con el promedio por celdas y el margen, las copias quedan a 3 bits como máximo y las fotos distintas a 12 como mínimo. Hay una prueba con 50 fotos al azar que lo fija. Los archivos anteriores a la fase 3 quedan sin `PHash`: la tabla es de solo inserción y no se recalculan. Si los bytes no son una imagen decodificable, queda en null (antes de este arreglo, un JPEG dañado hacía fallar la ingesta del soporte).
- A07 compara solo dígitos y acepta que uno de los dos traiga el DV pegado al final solo si es el que calcula `NitDian` (`9001234568` es la empresa `900123456`; `9001234561` no). Si la factura no trae comprador, no hay alerta. El documento del comprador se guarda en `Soporte.NitComprador` y nunca va en el texto.
- A08: la lectura doble guarda lo impreso en `ValorImpreso`, `NitImpreso` y `FechaImpresa`, y los datos del soporte siguen saliendo del QR. Si esta segunda lectura falla de forma transitoria, el soporte entero se reintenta en el siguiente ciclo con el mismo `IntentosLectura` y el mismo tope de 10. Si Azure rechaza el archivo (permanente) o se agota el tope, el soporte queda leído por el QR (no se pierden sus datos ni recibe la marca `LecturaFallida`), con `QrSinComparar = true` y una A08 amarilla `A08:sincomparar:{soporteId}`: "No se pudo comparar el QR con lo impreso." Sin Azure configurado (desarrollo) no se compara ni hay alerta. Si el QR estaba incompleto y Azure completó los datos, lo que leyó Azure también se guarda como impreso. Una sola A08 por soporte con todo lo que no coincide.
- La prueba de lectura de una factura con QR y la de punta a punta de la Fase 2 cambiaron: ahora esperan una llamada más a Azure.

### A13, tarea diaria y marcas (bloque 2c)
- A13: el viaje está aprobado y la partida de su `CierreViaje`, después de la compensación FIFO de la cuenta, sigue distinta de 0 más de `Alertas:DiasPlazoPago` días después de creada (30 días exactos todavía no). Un pago parcial no la resuelve (cambia el pendiente y el texto); el que deja la partida en 0 sí. El hash usa el pendiente y la fecha de la partida, no los días, así que no cambia de un día a otro.
- Además de la tarea diaria, cada movimiento de la cuenta (cierre, reapertura, pago, ajuste) reevalúa, en su misma transacción, el viaje del movimiento y los viajes aprobados del conductor en modo `Soportes`: un pago resuelve A13 en el momento, sin esperar a la tarea.
- La tarea diaria (`TareaAlertasDiaria`) reevalúa los viajes aprobados en modo `Soportes`, cada uno en su propia transacción: si uno falla, se registra y sigue con los demás. Corre al arrancar y cada 24 horas.
- **A16 y A17 (no estaban en el documento):** las marcas `ValorDistinto` y `LecturaFallida` no tenían código. A16 (amarilla): el valor que escribió el conductor y el leído difieren en más de $1.000. A17 (amarilla): la lectura falló en todos los intentos y el soporte quedó sin lectura (no aplica a los recibos informales ni a las facturas que se quedaron con el QR).
- El lector ya no escribe marcas: foto y CUFE repetidos son A04, la fecha es A06, el valor distinto A16 y la lectura fallida A17, todas calculadas por el motor.
- **Migración de las marcas** (`MarcasAAlertas`): cada marca pasa a una alerta en estado `Resuelta` (no cuenta en el semáforo), con su texto original y "(marca de la fase 2)", la fecha de la marca y la clave `{código}:marca:{id}` para no chocar con las claves que calcula el motor. FotoRepetida y CufeRepetido → A04 roja, FechaFueraDelViaje → A06, ValorDistinto → A16 y LecturaFallida → A17, amarillas. Todas las marcas existentes son de viajes que el bloque 1 dejó en modo `Planilla`, que no tienen alertas. La tabla se elimina en la migración siguiente (`EliminarSoporteMarcas`), después de comprobar que nada la lee. Hay una prueba que corre las migraciones paso a paso en una base propia.
- **Panel:** la columna "Marcas" de la pestaña Soportes ahora muestra las alertas vigentes (no resueltas) del soporte, con su código y su texto; el frontend solo cambió el mapa de nombres (de los 5 tipos de marca a los códigos de alerta). La pestaña Alertas llega en el bloque 5.
- Las facturas QR de prueba ahora tienen un número único por defecto: la base de pruebas es compartida y dos facturas con el mismo NIT y número son un duplicado (A04).

### Semáforo y aprobación (bloque 3)
- El semáforo se guarda en `viajes.semaforo` (con índice, para filtrar) y lo recalcula el reevaluador al final de cada reevaluación, con `SemaforoViaje.Calcular`: **Rojo** si hay una roja abierta, aceptada o **rechazada**, **Amarillo** si hay amarillas abiertas, **Verde** si no. Las `Rechazada` cuentan con su nivel igual que las `Aceptada` (cambio pedido sobre el documento original): una roja rechazada es "un problema real" y deja el viaje en rojo; una amarilla decidida, aceptada o rechazada, no cuenta. Las `Resuelta` nunca cuentan, tengan o no decisión. Solo se escribe si cambió, y sobre la instancia rastreada si quien llama ya tiene el viaje, para no dejarle un xmin viejo. La migración `SemaforoYAprobacion` calcula el semáforo de los viajes que ya tenían alertas.
- **Alertas de un soporte rechazado**: el motor no evalúa los soportes rechazados (su valor ya no cuenta en el saldo), así que sus alertas (las que tienen `SoporteId`) pasan a `Resuelta` al rechazarlo, en la misma transacción, aunque estuvieran decididas (conservan la decisión). Si el soporte vuelve a aceptarse, la misma fila se reabre sin decisión, con su auditoría `AlertaReabierta`. Las alertas de otros soportes que lo duplican (A04, A05) se mantienen: los rechazados siguen contando como originales.
- `POST /api/viajes/{id}/alertas/{alertaId}/decidir` (PuedeRevisar): `Aceptar` o `Rechazar`, comentario obligatorio y la `version` (xmin) que leyó el cliente (409 si cambió, también si el reevaluador la reabrió). Una roja solo la **acepta** un Administrador (403); un Revisor sí puede rechazarla. Una `Resuelta` no se decide (409). Se puede cambiar una decisión. La decisión, su auditoría (`AlertaDecidida`, con la decisión anterior) y el semáforo van en una sola transacción. Rechazar la alerta de un soporte no rechaza el soporte.
- `GET /api/viajes/{id}/alertas` (PuedeLeer): semáforo, número de abiertas y todas las alertas (primero las vigentes, las rojas antes), con quién y cuándo decidió.
- **Aprobar en modo `Soportes`**: dentro de la transacción del cierre (con el conductor y el viaje bloqueados) se reevalúan las alertas; con alguna abierta responde 422 con la lista (`alertasAbiertas`: id, código, nivel, detalle y soporte); si el semáforo queda en rojo, un Revisor recibe 403 y un Administrador sin `justificacion` 422. La justificación se guarda en `Viaje.JustificacionAprobacion` y en la auditoría `ViajeCerrado`, con el semáforo. Si no está en rojo, la justificación que se mande se ignora. En modo `Planilla` no cambia nada y el cuerpo puede ir vacío.
- `GET /api/viajes` acepta `semaforo` (Verde, Amarillo o Rojo; otro valor da 422) y `vehiculoId`, además de los filtros que ya tenía (estado, conductor, placa y fechas), y devuelve el semáforo y el número de alertas abiertas. El detalle del viaje también trae el semáforo, las alertas abiertas y la justificación de la aprobación.
- **SharePoint**: ni el semáforo ni las alertas se publican. El campo `Semaforo` de la lista Viajes (lo crea `1-Crear-SitioViajes.ps1`) queda vacío: el publicador nunca lo escribe, para que el conductor no vea qué señales antifraude se dispararon. Sigue viendo solo el estado de sus soportes y el saldo estimado. Hay una prueba que lo comprueba con una alerta roja.
- Las pruebas que solo necesitan un viaje de la app aprobado usan un ayudante (`AprobacionPruebas`): un Administrador acepta las alertas abiertas por la API y aprueba con justificación.
- Las fotos de prueba sin QR (`ImagenesQr.FotoSinQr`) ahora llevan bloques grandes al azar: antes todas se parecían y, con la base de pruebas compartida, A05 las juntaba entre pruebas distintas según el orden en que corrieran.

### Expediente (bloque 4)
- **Licencia de PDFsharp/MigraDoc:** se fijó la **6.2.4**, la última MIT. Desde la 6.5.0 (y la 7.0.0-preview-2), ambas del 14 de octubre de 2026, la licencia es **AGPL-3.0-only**. El `.csproj` lo explica y Dependabot ignora las versiones `>= 6.5.0`. No actualizar sin revisar la licencia.
  - Dónde se verificó (la licencia que declara el propio paquete, en su `.nuspec`, y la que publica NuGet):
    - 6.2.4, `<license type="expression">MIT</license>`: https://api.nuget.org/v3-flatcontainer/pdfsharp-migradoc/6.2.4/pdfsharp-migradoc.nuspec · https://www.nuget.org/packages/PDFsharp-MigraDoc/6.2.4/license
    - 6.5.0, `<license type="expression">AGPL-3.0-only</license>`: https://api.nuget.org/v3-flatcontainer/pdfsharp-migradoc/6.5.0/pdfsharp-migradoc.nuspec · https://www.nuget.org/packages/PDFsharp-MigraDoc/6.5.0/license
    - Catálogo de NuGet de la 6.5.0 (`licenseExpression: AGPL-3.0-only`): https://api.nuget.org/v3/catalog0/data/2026.10.14.09.10.09/pdfsharp-migradoc.6.5.0.json
  - No se revisaron el archivo LICENSE del repositorio de empira en ese tag ni la nota de la versión.
- PDFsharp 6.2.4 trae `System.Security.Cryptography.Pkcs` 8.0.1, con dos vulnerabilidades conocidas (GHSA-2fmv-rv2c-59x7, moderada, y GHSA-846f-f764-76mx, alta): se fijó la 10.0.14 como dependencia directa.
- **Fuentes:** Liberation Sans Regular y Bold 2.1.5 (SIL Open Font License 1.1, licencia en `LogisticaBackend/Recursos/Fuentes/LICENSE-LiberationFonts.txt`), incrustadas en el ensamblado.
  - Origen: versión 2.1.5 de https://github.com/liberationfonts/liberation-fonts/releases/tag/2.1.5, archivo https://github.com/liberationfonts/liberation-fonts/files/7261482/liberation-fonts-ttf-2.1.5.tar.gz (2.385.008 bytes).
  - SHA-256 del `.tar.gz`: `7191c669bf38899f73a2094ed00f7b800553364f90e2637010a69c0e268f25d0`.
  - SHA-256 de lo que se incluyó (idéntico a lo que trae el `.tar.gz`): `LiberationSans-Regular.ttf` `76d04c18ea243f426b7de1f3ad208e927008f961dc5945e5aad352d0dfde8ee8`, `LiberationSans-Bold.ttf` `788abee4c806d660e8aee46689dd8540cd4bb98da03dcc9d171ce3efd99a9173`, `LICENSE-LiberationFonts.txt` (el `LICENSE` del `.tar.gz`) `93fed46019c38bbe566b479d22148e2e8a1e85ada614accb0211c37b2c61c19b`. `FuentesExpediente` (un `IFontResolver`) resuelve cualquier familia a Liberation Sans, así que el PDF no depende de las fuentes del sistema.
- **Cuándo se genera:** la aprobación marca `Viaje.ExpedientePendiente = true` en su propia transacción; al confirmarse, el expediente se genera en otra (con el viaje bloqueado para no duplicar el número) y quita la marca. Si falla, la aprobación no se revierte: queda pendiente, se audita `ExpedienteFallido` y la tarea de reintentos (cada 10 minutos) lo genera. Solo para viajes en modo `Soportes`.
- **JSON canónico:** versión de formato 1, propiedades en orden fijo, listas ordenadas por id, sin sangría, camelCase, fechas ISO 8601 en UTC y caracteres fuera de ASCII escapados (`\uXXXX`), para que los mismos datos den los mismos bytes en cualquier máquina. Lleva: el viaje (con el código y el nombre del conductor, sin la cédula), los soportes **aceptados** (valores, categoría efectiva, proveedor, CUFE, número y fecha de factura y el SHA-256 de cada foto), los traslados, las justificaciones vigentes, la conciliación, **todas** las alertas del viaje con su estado y decisión, y la aprobación (quién, cuándo, semáforo, justificación, saldo y el id del movimiento de cierre). Se guarda como **texto**, no `jsonb` (jsonb reordena y cambiaría los bytes), en `expedientes_viaje`, que es de solo inserción (trigger).
- **PDF:** datos del viaje y de la aprobación, soportes aceptados, traslados, totales por categoría y conciliación, justificaciones, alertas con su decisión y miniaturas JPEG (480 px de ancho) de las fotos JPEG y PNG de los soportes aceptados; el SHA-256 del JSON va al pie de cada página y en el campo "Asunto" del PDF. Se guarda en el almacén como las fotos (nombre = SHA-256, nunca se sobrescribe). Una foto que no está en el almacén se omite y queda en el log.
- **Reabrir:** limpia la marca de pendiente y la justificación de la aprobación. Volver a aprobar genera el expediente número 2; el 1 se conserva y se consulta con `?numero=1`.
- **Endpoints** (PuedeLeer): `GET /api/viajes/{id}/expediente.pdf` y `.json` (el más reciente o `?numero=`), con `nosniff`, `inline` y `no-store`; el JSON se entrega con los bytes exactos del hash. `GET /api/viajes/{id}/expediente/verificar` recalcula el SHA-256 del JSON guardado y, además, el del PDF en el almacén.
- El detalle del viaje trae `expedientePendiente` y el número de expedientes.
- **Verificado en Linux sin fuentes:** las pruebas `ExpedienteTests` (JSON, hash, fuentes, PDF y miniaturas) corrieron dentro de `mcr.microsoft.com/dotnet/sdk:10.0` (arm64), que no trae `/usr/share/fonts` ni `fc-list`; además se borró `/usr/share/fonts` antes de correrlas. Pasaron las 6: el PDF solo depende de las fuentes incrustadas, y SkiaSharp (nativos `NoDependencies`) genera las miniaturas en Linux.

### Panel (bloque 5)
- **Bandeja:** columnas Semáforo (badge con ícono y texto "Verde/Amarillo/Rojo", y `aria-label` con el número de alertas abiertas) y Alertas abiertas. Filtros por semáforo, estado, conductor (todos, activos e inactivos), placa y fechas; cada filtro tiene su nombre accesible ("Filtrar por…") para no confundirse con los campos del formulario de abrir viaje.
- **Detalle:** el semáforo va junto al estado (solo en modo `Soportes`). Pestañas Resumen, Soportes, Conciliación y, en modo `Soportes`, Alertas (con el número de abiertas).
- **Conciliación:** declarado, soportado (con lo "por regla" del porcentaje debajo), justificado y diferencia que falta cubrir por categoría; totales y saldo calculado frente al declarado. "Justificar sin soporte" solo aparece en las categorías con algo por justificar, para Revisor y Administrador, con el viaje sin aprobar y en modo `Soportes`; el valor propuesto es lo que falta y no deja pasar del tope. Las justificaciones se pueden anular (con motivo). En modo `Planilla` la tabla es informativa.
- **Alertas:** nivel (con texto), código y nombre corto, detalle, enlace a la foto del soporte, estado y quién decidió, cuándo y con qué comentario (también en las resueltas). Aceptar y rechazar piden comentario y mandan la versión (xmin) que se leyó. En una roja, "Aceptar" solo aparece para el Administrador; el Revisor ve por qué. Consulta solo lee.
- **Aprobar:** con alertas abiertas, el botón queda deshabilitado y dice cuántas faltan; en rojo, el Revisor ve que solo un Administrador puede aprobarlo y el Administrador abre un cuadro con la justificación obligatoria ("Aprobar en rojo"). En verde, o en modo `Planilla`, aprueba como siempre. La justificación de una aprobación en rojo se muestra en el detalle.
- **Expediente** (viajes aprobados en modo `Soportes`): enlaces para descargar el PDF y el JSON (mismo origen, con la cookie de sesión) y "Verificar", que dice si el JSON y el PDF coinciden con su SHA-256; si está pendiente, lo avisa.
- Pruebas con MSW (`PanelFase3.test.tsx`) para cada pantalla y cada regla de permisos visible.

### Prueba de punta a punta (bloque 6)
- Un solo `[Fact]` con los 7 pasos. C01 abre el viaje en `FKP364` desde la app (flete 3.000.000, porcentaje 300.000; traslado 1.000.000). Los soportes: factura con QR de 200.000 e impreso de 260.000 (A08), factura con el CUFE de una factura que C02 ya tenía en su viaje (A04, sembrada directo en la base), un tiquete y la misma foto reducida al 60 % y recomprimida en JPEG 45 (A05 solo en la copia), factura a nombre de un tercero (A07) y recibo informal con nombre pero sin documento (A12). Las facturas que no deben dar A07 llevan como comprador el NIT de la empresa de pruebas.
- La planilla declara ACPM 380.000 contra 300.000 soportados (A01 roja, 80.000 > 50.000) y un saldo nuevo de 0 (A03). El Revisor recibe 422 al aprobar (con la lista) y 403 al aceptar la roja. El Administrador justifica 30.000 en ACPM (A01 queda con 50.000 y se reabre), decide todas y aprueba en rojo con justificación: el `CierreViaje` es el saldo calculado (417.400 + 300.000 + 30.000 − 1.000.000 = −252.600) y el expediente verifica (JSON y PDF).
- Un soporte nuevo después de aprobado se rechaza en la ingesta y deja A15. A los 30 días no hay A13; a los 31 la tarea diaria la crea; un descuento de nómina de 252.600 salda la partida, resuelve A13 y deja el viaje `Saldado`.
- Al final se revisan todas las escrituras a SharePoint de la prueba: ninguna lleva el campo `Semaforo`, un código de alerta (`A00`–`A99`), las palabras "alerta", "semáforo" o "Rojo", ni el texto de ninguna alerta. El conductor sí ve el estado de su viaje (`Saldado`) y su saldo (0).
- Para la prueba, el texto del QR de prueba (`ImagenesQr.TextoConClaves`) acepta el comprador (`DocAdq`); por defecto sigue siendo consumidor final.

### Auditoría dentro de la transacción (bloque 7)
- `IAuditoriaService.Registrar` agrega el evento al mismo `DbContext` de la operación: se guarda con su `SaveChanges` y en su transacción. `RegistrarAparteAsync` guarda en otra conexión, solo para lo que debe quedar aunque la operación no se haga.
- **En la transacción:** cuenta (saldo inicial, cierre y reapertura de viajes, pagos y ajustes), traslados, abrir viaje desde el panel, planilla, justificaciones, aceptar y rechazar soportes, ingesta (perfil, viaje, envío a revisión, planilla sin lectura, soporte recibido o editado, reporte recibido, elemento eliminado), cuenta Microsoft, conductores, vehículos, reportes atendidos y usuarios (las llamadas a `UserManager` van dentro de una transacción explícita). La lectura ya no tiene auditorías propias; las de alertas y expediente ya iban en la transacción.
- **Aparte:** autenticación (inicio de sesión fallido y exitoso, segundo factor, bloqueo, cierre de sesión, cambio de contraseña, 2FA y códigos de recuperación), `SoporteSospechoso`, errores de sincronización y publicación, `ExpedienteFallido` y `ConsolidadoDescargado`.
- Pruebas (`AuditoriaTransaccionalTests`): si la operación falla después de auditar no queda auditoría; si la auditoría no se puede guardar, la operación no se confirma; y por cada grupo, normal (queda la auditoría) y con una auditoría que falla (la operación tampoco queda). Comparar el `xmin` de las filas no sirve: EF Core abre un savepoint en cada `SaveChanges` y PostgreSQL les da el id de la subtransacción.
- **Posible mejora:** auditar los 403 (`AccesoDenegado`, aparte, con ruta y usuario). Hoy no se auditan.

## Reservados (sin implementar)
- **A10** (peajes fuera de ruta o con otra tarifa): necesita las tarifas por categoría de vehículo.
- **A11** (foto de galería o tomada a una pantalla): necesita metadatos de la app que todavía no existen.

## Pendiente
- A10 y A11 (ver "Reservados").
- Auditar los 403 (ver "Auditoría dentro de la transacción").
- Lo que sigue de la Fase 2: la prueba en el tenant real y `SharePoint:Habilitado` en `false` hasta terminarla (ver `docs/fase2-estado.md`).
