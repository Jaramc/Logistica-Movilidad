# Hallazgos de las pruebas E2E y de ataque

Rama `test/e2e-ataque` (PROMPT_E2E). Un hallazgo no se corrige en esta rama sin visto bueno. Su prueba queda en la suite
con `test.fail()` y un comentario con el ID.

Severidad: **Crítica** (ver o cambiar datos ajenos, saltarse el inicio de sesión, aprobar sin permiso, ejecutar código),
**Alta** (rompe una regla de negocio o deja datos inconsistentes), **Media** (500, mensaje con detalles internos,
pantalla rota), **Baja** (texto, accesibilidad, comodidad).

## Resumen

Hasta el bloque 6: 28 hallazgos, 1 crítico (corregido), 5 altos, 12 medios y 10 bajos. El resumen final, con la recomendación de qué corregir primero, se completa en el bloque 11.

**Corregido:** H12 (un conductor cambia elementos ajenos), en el PR #24.

**Corregir primero (decidido):** H10 (los códigos de recuperación dejan de servir) y H08 (la cookie sirve después del
logout).

Para ver por qué falla cada uno: `E2E_VER_HALLAZGOS=1 npx playwright test <archivo> --project=chromium-escritorio`.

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
| H08 | Alta · **corregir primero** | Iniciar sesión (contraseña + TOTP) → copiar la cookie `__Host-logistica` → cerrar sesión → usar la copia en otra sesión. | 401: la sesión cerrada ya no sirve. | 200 durante la vida de la cookie (30 min de inactividad, 8 h máximo). El logout solo la borra del navegador (`SignOutAsync`) y no cambia el security stamp. Quien la haya copiado (equipo compartido, proxy, malware) sigue entrando. | `ataque/autenticacion.spec.ts` › H08 |
| H09 | Media | Revisor con sesión abierta → un Administrador lo desactiva → el revisor hace otra petición. | 401 en la siguiente petición. | 200 hasta 5 minutos más: desactivar cambia el security stamp, pero la cookie solo se revalida cada `Seguridad:IntervaloValidacionSesion` (5 min por defecto, como en producción). A los 5 min 30 s sí queda fuera (prueba aparte que pasa). | `ataque/autenticacion.spec.ts` › H09 |
| H10 | Alta · **corregir primero** | Usuario con 10 códigos de recuperación → entra con uno → después intenta entrar con otro, distinto. | Cada código sirve una vez; los demás siguen sirviendo. | Después del primero, ninguno sirve (401), aunque el contador dice que quedan 9. `UsuarioStore` guarda los códigos como hash y sobrescribe `ReplaceCodesAsync`; `RedeemCodeAsync` de Identity le pasa los restantes, que ya son hashes, y se guarda el hash del hash. Quien perdió el teléfono y gastó un código queda sin respaldo; solo un Administrador puede reiniciar su 2FA. | `ataque/autenticacion.spec.ts` › H10 |
| H11 | Media | Revisar o cargar una planilla con un archivo que Azure rechaza (4xx distinto de 429: imagen corrupta o que no es un documento). | 422 con un mensaje claro: el archivo no se pudo leer y hay que subir otro. Un rechazo permanente de Azure no es un error del servidor. | 502 "Servicio externo no disponible… Intente de nuevo más tarde": `GlobalExceptionHandler` convierte toda `RequestFailedException` en 502, también los rechazos permanentes, y reintentar no lo arregla. | `ataque/ocr.spec.ts` › H11 |
| H12 | Crítica · **corregido en el PR #24** | Conductor A con un viaje abierto desde la app → el conductor B adjunta una foto de planilla al elemento del viaje de A y cambia su `EstadoApp` a `EnviadoARevision` → sincronización. | El cambio ajeno no se procesa, se audita y el viaje de A sigue Abierto. Igual con cualquier edición de un elemento ajeno (soportes, reportes, perfiles). | El viaje de A queda EnRevision con una planilla leída de la foto de B. Al procesar un viaje existente, la sincronización no comprueba quién hizo el cambio. Si B edita un soporte de A, el valor del sistema no cambia (se conserva la copia original), pero la auditoría no dice que lo editó otra persona. En el tenant las listas solo dejan editar lo propio (`WriteSecurity = 2`), pero no está verificado y el backend no tiene defensa propia. | `ataque/conductores.spec.ts` › H12 (2 pruebas, ya sin `test.fail()`) |
| H13 | Baja | Entrar como Revisor o Consulta → Conductores o Vehículos. Como Revisor, abrir un viaje aprobado. | La interfaz solo muestra lo que el rol puede hacer. | Conductores y Vehículos muestran los formularios y los botones de crear, editar, saldo inicial y desactivar a Revisor y Consulta; el viaje aprobado le muestra "Registrar pago o descuento" al Revisor. La API responde 403 en todos: no hay acceso indebido. | `ataque/permisos-datos.spec.ts` › H13 (3 pruebas) |
| H14 | Baja | `GET /api/conductores/999999/movimientos`. | 404, como `GET /api/conductores/999999`. | 200 con una lista vacía: parece un conductor sin movimientos. | `ataque/permisos-datos.spec.ts` › H14 |
| H15 | Alta | Un conductor sube dos tiquetes legítimos de la misma caseta de peaje (o dos facturas de la misma plantilla): mismo formato, distinto número, valor y fecha → sincronización. | Sin alerta, o amarilla: las lecturas se contradicen, así que no es la misma foto. | A05 **roja** "una foto es casi idéntica a la de el soporte #1" en el segundo. El dHash reduce la foto a 9×8 celdas y el texto que cambia casi no pesa. La alerta roja le impide aprobar al Revisor por un duplicado que no existe y acostumbra a aceptar las A05 verdaderas. **Corrección propuesta (rama de correcciones):** A05 roja solo si las lecturas no se contradicen; si los dos soportes tienen valor y fecha leídos y difieren en alguno, sin alerta o amarilla. | `ataque/duplicados.spec.ts` › H15 |
| H16 | Baja | Cualquier error de un controlador, p. ej. `GET /api/viajes/999999`. | `Content-Type: application/problem+json`. | `application/json`: `[Produces("application/json")]` lo cambia. El cuerpo sí es un ProblemDetails completo y sin detalles internos. | `ataque/entradas.spec.ts` › H16 |
| H17 | Media | `POST` de un traslado, una justificación o un pago con valor 0,001. | 422 "debe ser mayor que 0". | 500: pasa la regla "mayor que 0", se redondea a 0,00 y la restricción de la base lo rechaza. No queda nada guardado. | `ataque/entradas.spec.ts` › H17 |
| H18 | Media | Un carácter NUL (`\u0000`) en cualquier texto, en un filtro (`?placa=%00`) o en el correo del inicio de sesión. | 4xx. | 500 al guardar; 503 "la base de datos no está disponible" en los filtros y en `POST /api/auth/login`, **sin sesión**. PostgreSQL no admite U+0000. Cualquiera puede llenar el registro de falsas caídas de la base. | `ataque/entradas.spec.ts` › H18 |
| H19 | Media | `?pagina=2147483647&tamano=100` en viajes, planillas, auditoría o movimientos; auditoría desde 0001-01-01; consolidado de 9999-12-31. | 422 o una lista vacía. | 503 con la página (el salto se desborda y queda negativo) y 500 con las fechas. | `ataque/entradas.spec.ts` › H19 |
| H20 | Media | `POST /api/viajes/{id}/traslados` con medio `"99"`, `"-1"`, `"0"` o `"Transferencia,Efectivo"`. | 422: solo Transferencia, Efectivo o Giro. | 201: `Enum.TryParse` acepta números y listas. Queda guardado un traslado con medio "99", que sale así en el panel y en el expediente. Solo por la API (la interfaz usa una lista). Los filtros `estado` y `semaforo` de viajes usan la misma validación. | `ataque/entradas.spec.ts` › H20 |
| H21 | Media | Registrar un pago o un saldo inicial con fecha 2999-01-01, o un traslado con fecha 1900-01-01 (también 0001-01-01). | 422, como el traslado futuro. | 201. Los pagos y el saldo inicial no tienen límite de fecha; traslados y viajes solo rechazan el futuro. Por la interfaz basta con escribir mal el año. | `ataque/entradas.spec.ts` › H21 |
| H22 | Media | Viaje aprobado → Reabrir → motivo de 260 caracteres o más. | Se reabre, o 422 con el máximo. | 500. El motivo no tiene máximo (tampoco el `prompt` del panel) y, con el texto "Reversión del cierre…", no cabe en los 300 caracteres de la columna. La transacción se revierte. | `ataque/entradas.spec.ts` › H22 |
| H23 | Baja | Viaje de la app con manifiesto y un recibo con nota y vendedor → detalle del viaje. | El revisor ve lo que escribió el conductor. | El panel no muestra el manifiesto del viaje ni la nota y el vendedor del soporte, aunque la API los devuelve. En un recibo informal son los datos que permiten decidir. | `ataque/formularios.spec.ts` › H23 |
| H24 | Alta | Un soporte de la app que falla al guardarse por un error permanente (la prueba usa un NUL en la nota; en viajes y reportes también pasa con una fecha del año 1) → dos sincronizaciones. | Se reintenta, o el conductor y la administración se enteran. | El delta avanza y el soporte no entra nunca. El conductor no ve ningún aviso, y en la siguiente sincronización el estado vuelve a decir que no hay errores. Solo queda en la auditoría (`ErrorSincronizacionSharePoint`). No está verificado que SharePoint real deje pasar un NUL, pero cualquier otro error permanente haría lo mismo. | `ataque/entradas.spec.ts` › H24 |
| H25 | Media | La app crea un viaje con el flete vacío o ilegible (1e300). | El viaje no se abre y el conductor ve qué corregir, como con un flete negativo. | Se abre con flete 0 y sin aviso: el porcentaje del conductor sale en 0. **Regla propuesta:** flete obligatorio y mayor que 0, salvo un campo explícito "viaje sin carga" (pendiente de confirmar con la administración). | `ataque/entradas.spec.ts` › H25 |
| H26 | Baja | `POST /api/conductores/{id}/ajustes` con valor 0 (o 0,001). | 422. | 201: queda un movimiento de $0 en la cuenta del conductor. Solo por la API: los ajustes no tienen pantalla. | `ataque/entradas.spec.ts` › H26 |
| H27 | Baja | Escribir `1e309` en un campo de dinero. | Error o campo vacío. | Queda $ 1.309: se quitan las letras y se usan los dígitos que sobran. | `ataque/formularios.spec.ts` › H27 |
| H28 | Baja | Origen, destino o nombre con solo espacios invisibles (U+200B, U+2060, U+FEFF, U+3164), por la API o desde la app. | 422 o aviso al conductor, como ya pasa con los espacios normales, U+00A0 y U+3000. | Se aceptan y en el panel se ven vacíos. **Corrección propuesta:** recortar con todos los espacios Unicode, incluidos los invisibles, y rechazar el texto si queda vacío. | `ataque/entradas.spec.ts` › H28 |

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

- **Bloque 5, permisos (decidido):** registrar pagos y descuentos de nómina es solo del Administrador. También crear,
  editar, dar saldo inicial y desactivar conductores y vehículos. La API tiene razón; los botones que la interfaz
  muestra a otros roles son hallazgos de interfaz.

## Por vigilar

- Varias entidades ponen la fecha de creación con la hora real (`DateTime.UtcNow` o `CURRENT_TIMESTAMP` en la base) en
  vez del reloj de la app. Con el reloj E2E adelantado, esas fechas quedan atrasadas. Revisar en el Bloque 9 (A13):
  si afecta la regla, se anota como hallazgo.
