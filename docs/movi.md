# Movi, el asistente del panel

Movi es un camión que se arma como robot y abre un chat en la esquina del panel. Responde preguntas sobre
viajes, conductores, soportes y NIT de empresas, y prepara acciones para que la persona las confirme.

## Configuración

| Dónde | Qué |
|---|---|
| Desarrollo | `dotnet user-secrets set Gemini:ApiKey "<clave>" --project LogisticaBackend` |
| Producción | `sudo ./poner-secreto.sh gemini_api_key` (Docker secret; ver `docs/despliegue.md`) |
| Modelo | `Gemini:Modelo` (por defecto `gemini-3.5-flash`; en producción, `GEMINI_MODELO` en `.env`) |
| Límite | `LimitePeticiones:MoviPorUsuario` (15 mensajes por minuto por persona) |

Sin clave, Movi se muestra "no disponible" y el resto del panel funciona igual. La clave nunca llega al
navegador: el backend llama a Gemini y a datos.gov.co, así que la CSP no cambia.

## Seguridad

- **Permisos.** Las herramientas de consulta llaman a las mismas acciones de los controladores que usa el panel,
  con la sesión de la persona, y exigen la misma política de autorización que declara cada acción
  (`InvocadorControladores`). Movi no tiene acceso directo a la base ni puede ver más que la persona.
- **Acciones.** Crear un viaje, aprobar un viaje, aceptar un soporte y registrar un pago solo se *preparan*: Movi
  devuelve una tarjeta con los datos y el botón Confirmar. Al confirmar, el panel manda la petición al endpoint normal,
  con sus validaciones, CSRF e idempotencia. La tarjeta vale 15 minutos y una sola vez, y solo para quien la
  pidió. La auditoría registra la acción a nombre de la persona con `"conAyudaDe":"Movi"`, y la pantalla de
  Auditoría lo muestra.
- **Inyección de instrucciones.** Notas de conductores, texto leído de facturas y datos del RUES van al modelo como
  respuesta de función, con un aviso de que son datos. Nunca van como instrucciones ni como mensaje de la persona.
  Aunque el modelo se confunda, no puede ejecutar nada: lo más que hace es proponer una tarjeta. Esto lo cubre
  `MoviTests.NotaConInstrucciones_LlegaComoDato_YNadaSeAprueba`.
- **Límites.** Hasta 1.000 caracteres por mensaje y 20 mensajes por conversación. Cada mensaje hace como máximo
  5 rondas de herramientas, con 4 llamadas por ronda.
- **Registro.** Por cada mensaje se anotan el usuario, la cantidad de mensajes, las herramientas usadas, la cantidad
  de tarjetas y la duración. No se guarda el texto de la conversación.

## Consulta de NIT (RUES)

La consulta va en vivo a datos.gov.co (API SODA de Socrata), con caché en memoria de 24 horas.

- **Conjunto de datos** (verificado el 18/12/2026): `c82u-588k`, "Personas Naturales, Personas Jurídicas y Entidades
  Sin Animo de Lucro", de Confecámaras.
- **Columnas usadas:** `nit`, `digito_verificacion`, `razon_social`, `sigla`, `organizacion_juridica`,
  `estado_matricula`, `camara_comercio` y `ultimo_ano_renovado`.
- **Solo personas jurídicas.** La consulta filtra `codigo_organizacion_juridica != '01'` (persona natural) y además
  descarta cualquier fila de persona natural. No se piden nombres, apellidos ni datos del representante legal.
- **Validación del NIT.** El dígito de verificación se calcula con el algoritmo de la DIAN (módulo 11).

## Pruebas

- `MoviTests` (integración, con un modelo simulado; el CI nunca llama a Gemini): permisos por rol, que no se crea
  nada sin confirmar, la marca en la auditoría, tarjetas ajenas o usadas, inyección y límites.
- `MoviUnitariasTests`: consulta al RUES, limpieza de la razón social, dígito de verificación y traducción al
  formato de Gemini.
- `Movi.test.tsx`: la transformación, el movimiento reducido, "no disponible" y que confirmar y descartar hagan lo
  que dicen.
- `e2e/pruebas/feliz/movi.spec.ts`: abre Movi, pregunta por un viaje, pide crear otro, confirma y revisa el viaje y
  la auditoría. En el entorno E2E el backend usa `ModeloMoviE2E`, un modelo fijo sin red.
