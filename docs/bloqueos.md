# Orden único de bloqueo

Corrección de H36 y H37, y de H38 (los errores transitorios de la base al sincronizar se reintentan; ver "Ingesta"). Antes, algunas operaciones revisaban el estado del viaje **antes** de
bloquearlo, y otra operación lo cambiaba en medio. Además, el orden de los bloqueos se cruzaba: las operaciones de
la cuenta iban conductor → viaje, y las del panel y la ingesta iban viaje → conductor. Estas últimas tomaban al
conductor sin decirlo: el `FOR KEY SHARE` que PostgreSQL toma al insertar en `publicaciones_pendientes`, que tiene
una llave foránea al conductor.

## La regla

1. **Primero el conductor** (`SELECT … FROM conductores … FOR UPDATE`).
2. **Después el viaje o los viajes** (`FOR UPDATE`), siempre del mismo conductor y en orden de id.
3. **Después lo demás**: soportes, traslados, justificaciones, alertas, planilla, movimientos y outbox.
4. **Toda revisión de estado va después de tomar los bloqueos.** Esto incluye "viaje aprobado", "viaje abierto",
   "soporte recibido" y el tope de una justificación. También los cálculos que dependen de ese estado: la
   conciliación, el saldo y las alertas.
5. **Lo externo va antes de los bloqueos**: SharePoint (historial, adjuntos y descargas), el OCR y Azure. Así nadie
   espera a la red con el viaje tomado. Las escrituras cortas de avisos en SharePoint sí van dentro, porque dependen
   de lo que se decide con el estado ya bloqueado.

Nadie escribe estos bloqueos a mano. Se toman con `BloqueoViaje` (`LogisticaBackend/Services/BloqueoViaje.cs`):

| Método | Para qué |
|---|---|
| `TomarViajeAsync(viajeId)` | Quien solo conoce el viaje. Lee su conductor sin bloqueo (no cambia nunca) y toma los dos |
| `TomarAsync(conductorId, viajeIds)` | El conductor y varios viajes suyos, en orden de id |
| `TomarConductorAsync(conductorId)` | Solo el conductor (por ejemplo, la ingesta de un viaje nuevo) |
| `ExigirViaje(viajeId)` | Falla si el viaje no se tomó en esta transacción |

`BloqueoViaje` recuerda lo tomado en la transacción actual (pedirlo otra vez no hace nada) y admite un solo
conductor por transacción. Tres cosas lo hacen cumplir:

- `ReevaluadorAlertas` exige el viaje tomado (`ExigirViaje`). Toda operación que cambia un viaje reevalúa sus
  alertas, así que si alguna llega sin `BloqueoViaje`, falla.
- `IReevaluadorAlertas.EnTransaccionAsync(viajeId, operacion)` abre la transacción, toma el conductor y el viaje, y
  solo después corre la operación (que carga, revisa el estado y guarda). Es la forma normal en los controladores.
- La prueba `NingunaConsultaTomaBloqueosAMano_SoloBloqueoViaje` falla si aparece un `FOR UPDATE`, `FOR SHARE`,
  `FOR KEY SHARE` o `LOCK TABLE` escrito a mano en el backend fuera de `BloqueoViaje.cs`.

## Inventario

Antes: cómo estaba en `main` (después del PR #26). Ahora: cómo queda con esta corrección.
C = conductor, V = viaje, KS(C) = el `FOR KEY SHARE` implícito por la llave foránea del outbox.

| Operación | Dónde | Antes | Ahora |
|---|---|---|---|
| Aprobar | `CuentaConductorService.CerrarViajeAsync` | Estado, planilla y **conciliación** sin bloqueo → C → V | C → V (y los aprobados del conductor) → estado, planilla y conciliación |
| Reabrir | `ReabrirViajeAsync` | Estado y pagos sin bloqueo → C → V | C → V → estado, pagos y cierre a revertir |
| Pago, ajuste, saldo inicial | `RegistrarPagoAsync`, `RegistrarAjusteAsync`, `RegistrarSaldoInicialAsync` | C → viajes en cualquier orden | C → el viaje del pago y los aprobados o saldados, en orden de id |
| Aceptar o rechazar soporte | `SoportesController` | Estado sin bloqueo → soporte + KS(C) → V | C → V → carga el soporte y revisa el estado del viaje |
| Justificar o anular | `ConciliacionController` | Estado y tope sin bloqueo → V (xmin) | C → V → estado y tope |
| Traslado | `ViajesController.RegistrarTraslado` | Estado sin bloqueo → V + KS(C) (V → C, interbloqueo con aprobar) | C → V → estado |
| Decidir alerta | `AlertasController.Decidir` | Alerta (xmin) → V | C → V → carga la alerta |
| Guardar planilla (panel) | `PlanillasController.GuardarPlanilla` | Saldo anterior sin C → planilla + KS(C) → V | C → V → viaje, planilla y saldo anterior. Nuevo: 409 si el viaje ya está aprobado |
| Expediente | `ExpedienteService.GenerarAsync` | V → estado | C → V → estado |
| Tarea diaria de alertas | `TareaAlertasDiaria` | V | C → V |
| Ingesta: viaje nuevo | `SincronizadorSharePoint` | INSERT V + KS(C) → V | C → revisa "viaje abierto" → INSERT V → V |
| Ingesta: envío a revisión (planilla) | idem | Graph y OCR dentro → V (xmin) + KS(C) → V | Graph y OCR **antes** → C → V → `Estado == Abierto` → planilla |
| Ingesta: soporte nuevo | idem | Estado sin bloqueo → descarga → INSERT → V | Descarga **antes** → C → V → estado (aprobado → rechazo + A15) → INSERT |
| Ingesta: edición de un soporte | idem | Soporte → V. No revisaba el viaje | Descarga **antes** → C → V → si el viaje está aprobado o saldado: archivos como evidencia, `EditadoTrasAprobacion`, A15 y aviso |
| Ingesta: reportes y perfiles | idem | Sin bloqueos | Sin bloqueos: no cambian viajes ni la cuenta |
| Lectura de soportes | `LectorSoportes` | Azure dentro de la transacción → soporte → V. No revisaba el viaje | Azure **antes** → C → V → soporte en Recibido y viaje no aprobado → guarda |
| Reevaluación de alertas | `ReevaluadorAlertas.ReevaluarAsync` | V al empezar (pero quien llama la dejaba al final) | Exige C y V ya tomados |
| Publicación | `PublicadorSharePoint` | Sin bloqueos (solo lee) | Igual |

## Excepción: la clave de idempotencia (H39)

En traslados, pagos, ajustes, saldo inicial y justificaciones, el filtro de idempotencia abre la transacción e
inserta la clave del envío **antes** de que la operación tome al conductor. Es una fila propia, sin relación con el
conductor ni con el viaje, y solo choca con otro envío de la misma clave. Ese otro envío espera en el índice único sin
tener nada tomado, así que no puede formar un ciclo con nadie. La operación usa esa misma transacción
(`EnTransaccionAsync` y la cuenta del conductor la reutilizan) y el filtro confirma la clave, la respuesta y la
operación juntas.

## Ingesta: lo externo primero y la versión del elemento

Cada elemento de Viajes o Soportes se procesa así:

1. **Sin transacción ni bloqueos:** se averigua a quién toca (el conductor y el viaje, leídos de la base) y se
   precarga lo externo: el historial de versiones, la lista de adjuntos, las descargas al almacén y el OCR de la
   planilla. Las descargas se guardan por SHA-256 y nunca se sobrescriben. Un soporte ya recibido solo se descarga
   si hay algo que comparar con el snapshot, para que los ecos de lo que publica el backend no gasten llamadas.
2. **Transacción:** se toman C y V. Si en el paso 1 se pidieron los adjuntos, se lee otra vez el elemento. Si su
   `ModificadoEn` ya no es el del delta, se descarta lo hecho: la transacción se revierte y los archivos se quedan
   en el almacén. Es un error **transitorio**: el `deltaLink` no avanza, va al log y no a la auditoría, y el
   elemento se vuelve a leer en el siguiente ciclo.
3. Con todo tomado se revisa el estado y se procesa. Lo que no se precargó se pide a SharePoint en ese momento
   (es correcto, solo que más lento).

Si el elemento falla:

- **Error transitorio (H38):** un interbloqueo (40P01), una serialización (40001), un bloqueo no disponible o
  agotado (55P03), una consulta cancelada por tiempo (57014), un error que Npgsql marca como transitorio o un
  conflicto de versión (xmin). Se audita como transitorio, el `deltaLink` no avanza y el elemento se reintenta en
  el siguiente ciclo. El orden único evita los interbloqueos con el panel; esto cubre los que vengan de fuera de él.
  Tope: si el mismo elemento falla de forma transitoria en 10 ciclos seguidos (`fallos_transitorios_sharepoint`), se
  detiene como un error permanente, con el último error. Si entra antes, la cuenta se borra.
- **Error permanente (H24):** el elemento queda en "Elementos detenidos" con el error, y el dueño ve un aviso en el
  propio elemento. El `deltaLink` avanza. Si el dueño lo corrige y entra, la detención se cierra sola; si no, un
  Administrador lo libera para reintentarlo. Si la detención no se puede guardar, se trata como transitorio.

## Qué pasa ahora en los choques

| Choque | Resultado |
|---|---|
| Aprobar y aceptar, rechazar, justificar, anular o registrar un traslado a la vez | La que toma al conductor primero pasa. Si gana la aprobación, la otra recibe 409 "Viaje ya aprobado". Si gana la otra, la aprobación la incluye en el saldo (o pide decidir una alerta nueva). El saldo del cierre siempre es el de la conciliación |
| Dos aprobaciones | La segunda espera y recibe 409 "El viaje ya fue aprobado." (antes era el 409 del xmin) |
| Ingesta de un soporte y aprobación | El soporte entra antes del cierre, o se rechaza como tardío con A15 y el aviso al conductor |
| Dos traslados o dos justificaciones (H35) | Ya no se interbloquean: las dos se ordenan y pasan. Ver H35 en `e2e-hallazgos.md` |
| Ingesta y una transacción ajena al orden único que causa un interbloqueo (H38) | PostgreSQL cancela una; si es la ingesta, el elemento se reintenta en el siguiente ciclo |
