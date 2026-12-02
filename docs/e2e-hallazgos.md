# Hallazgos de las pruebas E2E y de ataque

Rama `test/e2e-ataque` (PROMPT_E2E). Un hallazgo no se corrige en esta rama sin visto bueno. Su prueba queda en la suite
con `test.fail()` y un comentario con el ID.

Severidad: **Crítica** (ver o cambiar datos ajenos, saltarse el inicio de sesión, aprobar sin permiso, ejecutar código),
**Alta** (rompe una regla de negocio o deja datos inconsistentes), **Media** (500, mensaje con detalles internos,
pantalla rota), **Baja** (texto, accesibilidad, comodidad).

## Resumen

Hasta el bloque 3: 7 hallazgos, 0 críticos, 1 alto, 3 medios y 3 bajos. El resumen final, con la recomendación de
qué corregir primero, se completa en el bloque 11.

Para ver por qué falla cada uno: `E2E_VER_HALLAZGOS=1 npx playwright test pruebas/feliz/hallazgos-flujo.spec.ts`.

## Hallazgos

| ID | Severidad | Pasos para reproducir | Esperado | Obtenido | Prueba |
|---|---|---|---|---|---|
| H01 | Media | Viaje de la app con un soporte leído → pestaña Soportes → Aceptar. | El diálogo permite corregir la categoría que eligió el conductor. El backend lo admite (`categoria` en `POST /api/soportes/{id}/aceptar`, fase 3, bloque 1). | El diálogo solo tiene el valor y la justificación; la tabla ni siquiera muestra la categoría. Una categoría equivocada se queda así y la conciliación por categoría puede dar alertas A01 falsas. El flujo feliz la corrige por la API. | `feliz/hallazgos-flujo.spec.ts` › H01 |
| H02 | Baja | Viaje en modo Soportes → pestaña Soportes. | Un texto acorde a la fase 3: en modo Soportes el saldo lo calcula la conciliación. | "Solo informativo: en esta fase el saldo del viaje se sigue calculando con la planilla menos los traslados." (texto de la fase 2, se muestra siempre). | `feliz/hallazgos-flujo.spec.ts` › H02 |
| H03 | Baja | Auditoría → filtro "Acción". | El filtro ofrece todas las acciones que se auditan (54 en `AccionesAuditoria`). | Solo ofrece las 17 de la fase 1: no se puede filtrar por SoporteAceptado, ViajeCerrado, AlertaDecidida, PagoRegistrado… | `feliz/hallazgos-flujo.spec.ts` › H03 |
| H04 | Alta | Viaje sin FechaFin con planilla guardada cuya FechaFinal es anterior a la FechaInicio del viaje (p. ej., la foto es de otro viaje o el OCR leyó mal la fecha y nadie la corrigió) → Aprobar. | 422 con un mensaje que explique la fecha, antes de guardar la planilla o al aprobar. | 500 "Error interno". Al aprobar, la fecha de corte es la FechaFinal de la planilla y la restricción `ck_viajes_fechas_en_orden` revienta en la base. La transacción se revierte (no quedan datos a medias), pero bloquea la aprobación sin explicación. Se encontró en el flujo feliz: la planilla del fixture es de junio y el viaje de noviembre. **Pregunta para la corrección:** ¿la aprobación debe tomar la fecha final de la planilla como fecha de cierre del viaje? Se decide al corregir. | `feliz/hallazgos-flujo.spec.ts` › H04 |
| H05 | Media | Cualquier campo de dinero con valor (p. ej., "Valor aceptado" al aceptar un soporte, con $ 120.000) → entrar con Tab o con clic y escribir 100000 enseguida. | Queda $ 100.000. | En Chromium, $ 120.000.100.000 (pegado al anterior) o $ 0 si una tecla cae entre dos eventos. Al recibir el foco, `MoneyInput` cambia el texto y selecciona todo en un `setTimeout`: las teclas que llegan antes (equipo lento, teclas en cola) se pegan al valor anterior. En WebKit no se reprodujo. Clic, Fin y escribir agrega al final, como cualquier campo de texto: no es parte del hallazgo. | `feliz/hallazgos-flujo.spec.ts` › H05 |
| H06 | Media | Viaje abierto → Registrar traslado → valor 18.700.000 (un cero de más) → Guardar. | El panel pide confirmación para un valor fuera de lo usual (o tiene un tope más realista). | Se guarda sin aviso. Los topes del servidor son amplios: 20.000.000 por traslado, pago, flete o soporte, y ±100.000.000 en saldo inicial y ajustes. Igual en pagos. En justificaciones el tope es la diferencia de la categoría, que puede ser absurda si la planilla lo es. Los ajustes no tienen pantalla, solo API. | `feliz/hallazgos-flujo.spec.ts` › H06 |
| H07 | Baja | Detalle de un viaje abierto en el panel → el conductor sube un soporte y corre la sincronización. | El panel muestra lo nuevo solo, a más tardar en el intervalo de sincronización. | No aparece hasta recargar: `refetchOnWindowFocus` está en `false` y no hay consulta periódica (solo el indicador de sincronización, cada 60 s). | `feliz/hallazgos-flujo.spec.ts` › H07 |

## Pendientes fuera de esta rama

- **NIT de los fixtures (PR aparte, al terminar esta rama, sin reescribir el historial).** Hay que reemplazar por uno
  ficticio el NIT de la empresa que aparece en `LogisticaBackend.Tests/Fixtures/planilla_real_01.azure.json`,
  `LogisticaBackend.Tests/LectorPlanillaTests.cs` y `docs/ocr/planilla_real_01.campos.json`.

## Por anotar en su bloque

- **Bloque 10 (Media, decidido):** el panel no tiene rutas en la URL. Recargar pierde la vista, no hay enlaces a un
  viaje y el botón atrás no navega dentro del panel. En ese bloque se prueba lo que sí aplica: recargar en medio de
  un formulario, atrás después de cerrar sesión y la sesión vencida durante una acción.

## Decisiones sobre el documento

- **Bloque 3, paso 12 (decidido):** PagoEmpresa resta y DescuentoNomina suma, y la compensación FIFO aplica cada uno
  contra la partida más antigua de signo contrario. Por eso un pago y un descuento no saldan juntos el mismo viaje.
  Escenario: el viaje cierra a favor del conductor y la FIFO le descuenta primero el saldo inicial (−63.500). Luego
  un PagoEmpresa parcial (el viaje sigue Aprobado) y otro por el resto (Saldado). Aparte se registra un
  DescuentoNomina: la cuenta lo registra y el viaje sigue Saldado.

## Por vigilar

- Varias entidades ponen la fecha de creación con la hora real (`DateTime.UtcNow` o `CURRENT_TIMESTAMP` en la base) en
  vez del reloj de la app. Con el reloj E2E adelantado, esas fechas quedan atrasadas. Revisar en el Bloque 9 (A13):
  si afecta la regla, se anota como hallazgo.
