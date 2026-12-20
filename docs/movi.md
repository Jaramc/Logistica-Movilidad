# Movi, el asistente del panel

Movi es un camión que se arma como robot y abre un chat en la esquina del panel. Responde preguntas sobre
viajes, conductores, soportes y NIT de empresas, y prepara acciones para que la persona las confirme.

## Configuración

Movi usa Claude Haiku 5.5 por defecto, con el SDK oficial de Anthropic. Gemini sigue disponible con
`Movi:Proveedor = gemini`.

| Dónde | Qué |
|---|---|
| Desarrollo | `dotnet user-secrets set Claude:ApiKey "<clave>" --project LogisticaBackend` |
| Producción | `sudo ./poner-secreto.sh claude_api_key` (Docker secret; ver `docs/despliegue.md`) |
| Modelo | `Claude:Modelo` (por defecto `claude-haiku-5-5`; en producción, `CLAUDE_MODELO` en `.env`) |
| Proveedor | `Movi:Proveedor`: `claude` (por defecto) o `gemini` (`MOVI_PROVEEDOR` en `.env`) |
| Límite por minuto | `LimitePeticiones:MoviPorUsuario` (15 mensajes por minuto por persona) |
| Cupo diario | `Movi:CupoDiarioPorUsuario` (50) y `Movi:CupoDiarioTotal` (500); 0 = sin cupo |

Sin clave, Movi se muestra "no disponible" y el resto del panel funciona igual. La clave nunca llega al
navegador: el backend llama a Claude y a datos.gov.co, así que la CSP no cambia.

## Consumo de tokens

Lo que limita el gasto, de lo más fino a lo más grueso:

- **Modelo económico:** Claude Haiku 5.5 (US$ 0,10 por millón de tokens de entrada y US$ 0,50 de salida, a
  diciembre de 2026). Una pregunta típica (unos 10.000 tokens de entrada y 500 de salida) cuesta alrededor de
  US$ 0,001.
- **Sin razonamiento extendido y con esfuerzo bajo** (`Claude:Esfuerzo`, por defecto `low`).
- **Respuestas cortas:** como máximo 1.024 tokens de salida por respuesta (`Claude:MaximoTokensRespuesta`). Si una
  respuesta se corta, una llamada a medias no se ejecuta.
- **Caché:** las instrucciones y las herramientas se repiten en cada pregunta y en cada ronda; desde la segunda vez
  cuestan cerca del 10 %.
- **Límites de la conversación:** 1.000 caracteres por mensaje, 20 mensajes y 5 rondas de herramientas por pregunta.
- **Cupo diario:** 50 preguntas por persona y 500 en todo el panel (hora de Colombia). Al llegar, Movi responde
  429 con una explicación y el resto del panel sigue igual. El conteo vive en memoria: si la API se reinicia, el
  día vuelve a cero.
- **Tope de dinero:** la cuenta de la API de Claude funciona con saldo prepagado; Movi no puede gastar más que eso.
- **Registro:** cada pregunta anota en el log los tokens de entrada, salida y caché, sin el texto de la conversación.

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
  de tarjetas, la duración y los tokens. No se guarda el texto de la conversación.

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

- `MoviTests` (integración, con un modelo simulado; el CI nunca llama a Claude ni a Gemini): permisos por rol, que no
  se crea nada sin confirmar, la marca en la auditoría, tarjetas ajenas o usadas, inyección, límites y cupo diario.
- `MoviUnitariasTests`: consulta al RUES, limpieza de la razón social, dígito de verificación, traducción a los
  formatos de Claude y de Gemini, y el cupo diario.
- `Movi.test.tsx`: la transformación, el movimiento reducido, "no disponible" y que confirmar y descartar hagan lo
  que dicen.
- `e2e/pruebas/feliz/movi.spec.ts`: abre Movi, pregunta por un viaje, pide crear otro, confirma y revisa el viaje y
  la auditoría. En el entorno E2E el backend usa `ModeloMoviE2E`, un modelo fijo sin red.
