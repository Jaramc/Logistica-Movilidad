# Hallazgos de las pruebas E2E y de ataque

Rama `test/e2e-ataque` (PROMPT_E2E). Un hallazgo no se corrige en esta rama sin visto bueno. Su prueba queda en la suite
con `test.fail()` y un comentario con el ID.

Severidad: **Crítica** (ver o cambiar datos ajenos, saltarse el inicio de sesión, aprobar sin permiso, ejecutar código),
**Alta** (rompe una regla de negocio o deja datos inconsistentes), **Media** (500, mensaje con detalles internos,
pantalla rota), **Baja** (texto, accesibilidad, comodidad).

## Resumen

Sin hallazgos todavía (bloque 1).

## Hallazgos

| ID | Severidad | Pasos para reproducir | Esperado | Obtenido | Prueba |
|---|---|---|---|---|---|

## Pendientes fuera de esta rama

- **NIT de los fixtures (PR aparte, al terminar esta rama, sin reescribir el historial).** Hay que reemplazar por uno
  ficticio el NIT de la empresa que aparece en `LogisticaBackend.Tests/Fixtures/planilla_real_01.azure.json`,
  `LogisticaBackend.Tests/LectorPlanillaTests.cs` y `docs/ocr/planilla_real_01.campos.json`.

## Por anotar en su bloque

- **Bloque 10 (Media, decidido):** el panel no tiene rutas en la URL. Recargar pierde la vista, no hay enlaces a un
  viaje y el botón atrás no navega dentro del panel. En ese bloque se prueba lo que sí aplica: recargar en medio de
  un formulario, atrás después de cerrar sesión y la sesión vencida durante una acción.

## Por vigilar

- Varias entidades ponen la fecha de creación con la hora real (`DateTime.UtcNow` o `CURRENT_TIMESTAMP` en la base) en
  vez del reloj de la app. Con el reloj E2E adelantado, esas fechas quedan atrasadas. Revisar en el Bloque 9 (A13):
  si afecta la regla, se anota como hallazgo.
