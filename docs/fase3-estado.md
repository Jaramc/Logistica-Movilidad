# Fase 3: conciliación, alertas antifraude, semáforo y expediente

Rama: `feat/fase3-conciliacion` (desde `main` en `85d29ba`, con la Fase 2 fusionada).

Principio: **el soporte manda, la planilla se compara.** En los viajes que llegan de la app el saldo lo calcula el sistema con los soportes aceptados; lo escrito en la planilla queda como "declarado". Cada diferencia genera una alerta que una persona decide. Convención de signo: positivo = la empresa le debe al conductor.

## Bloques hechos

| Bloque | Commit | Qué quedó |
| --- | --- | --- |
| 1. Modo de liquidación y conciliación | `7907e17` | `Viaje.ModoLiquidacion` (`Planilla` para el panel y los viajes existentes, `Soportes` para los de la app). `ConciliacionViaje.Calcular` (función pura), justificaciones sin soporte (se anulan, nunca se borran), `GET /api/viajes/{id}/conciliacion`, cierre con el saldo calculado, `SaldoEstimado` publicado con la misma conciliación y categoría corregida al aceptar un soporte. |
| 2a. Alertas: entidad, reevaluador y reglas de estado | este commit | `AlertaViaje` (única por viaje y clave), `MotorAlertas.Evaluar` (función pura), `ReevaluadorAlertas` y las reglas A01, A02, A03, A06, A09, A12, A14 y A15. |

## Configuración

| Clave | Por defecto | Uso |
| --- | --- | --- |
| `Liquidaciones:PorcentajeFlete` | `0.10` | Porcentaje del flete que se reconoce sin soporte. |
| `Liquidaciones:RedondeoPorcentaje` | `Abajo` | `Abajo` (697.680 → 697.600, como la planilla real) o `Cercano`. |
| `Alertas:UmbralRojo` | `50000` | A01 pasa a roja si una categoría o la suma de todas pasa de este valor. |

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
- Semáforo (`SemaforoViaje.Calcular`, función pura; se guarda en el viaje en el bloque 3): Rojo con una roja abierta o aceptada, Amarillo con amarillas abiertas, Verde si no. Las `Resuelta` nunca cuentan, tengan o no decisión; las `Rechazada` tampoco.
- A01 no mira la categoría PORCENTAJE (la cubre A14). Si la suma de las diferencias pasa del umbral, todas las A01 del viaje quedan rojas. "Pasa de" es estrictamente mayor: 50.000 exactos es amarilla.
- A02: diferencia = total escrito − (Σ soportes aceptados + porcentaje + Σ justificado), es decir, contra el calculado. Si queda en 0 no hay alerta: en junio, con los 50.000 justificados, A02 se resuelve.
- A03 usa como saldo anterior el saldo de la cuenta antes del cierre del viaje: el actual si no está aprobado, o el de justo antes de su `CierreViaje` si lo está.
- Las reglas de soportes (A06, A09, A12) no miran los soportes rechazados.
- A06 deja de depender de "hoy" en el hash: en un viaje abierto el fin es hoy, pero el hash solo usa la fecha de la factura y las del viaje.
- A15 es una alerta de **evento**: la crea la ingesta al rechazar un soporte de un viaje aprobado (una por elemento de SharePoint) y el reevaluador no la resuelve.
- Los textos de las alertas no llevan datos personales (A09 no muestra el NIT; se refiere al soporte por su número).

## Reservados (sin implementar)
- **A10** (peajes fuera de ruta o con otra tarifa): necesita las tarifas por categoría de vehículo.
- **A11** (foto de galería o tomada a una pantalla): necesita metadatos de la app que todavía no existen.

## Pendiente
- Bloque 2b: A04, A05 (hash perceptual), A07 y A08 (lectura doble QR + Azure).
- Bloque 2c: A13 con la tarea diaria y la migración de `soporte_marcas` a alertas.
- Bloques 3 a 6.
