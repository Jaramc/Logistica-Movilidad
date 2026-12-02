# Fase 2: estado de la bandeja de soportes desde SharePoint

Rama: `feat/fase2-sharepoint` (desde `main` en `b13b4a4`).

Todo lo de esta fase se probó con el **falso de SharePoint** (`SitioViajesFalso`) y un **falso de Azure**. No se ejecutó nada contra un Microsoft 365 real. Los ejemplos usan datos ficticios (`contoso.sharepoint.com`, `conductor1@ejemplo.com`, `C01`).

## Bloques hechos

| Bloque | Commit | Qué quedó |
| --- | --- | --- |
| Previo | `e1ea0fc` | `.gitignore` con `*.pfx`, `*.cer`, `*.key`. |
| 1. Aprovisionamiento | `5654630` | `infra/sharepoint/`: `1-Crear-SitioViajes.ps1`, `2-Registrar-AppBackend.ps1` y README (PnP.PowerShell 3.x). `Invoke-ScriptAnalyzer` sin hallazgos. |
| 2. Vínculo con Microsoft 365 | `e7fddd6` | `Conductor.EntraObjectId` (único) y `CuentaMicrosoft`; `PUT /api/conductores/{id}/cuenta-microsoft` (Administrador, auditado, UPN enmascarado para los demás roles); `Viaje.AnticipoDeclarado` y `Viaje.SpItemId`. |
| 3. Entidades de la bandeja | `5ca1898` | `Soporte`, `SoporteArchivo` (solo inserción, con trigger), `ReporteConductor`, `PerfilSharePoint`, `SyncEstado`, `PublicacionPendiente`; `IAlmacenArchivos` en disco (tipo por bytes iniciales, tope de 15 MB, nunca sobrescribe ni borra). |
| 4. Cliente de SharePoint | `c02755b` | `ISitioViajes` con Graph (delta, campos) y REST (adjuntos), certificado, resiliencia (`Retry-After`, reintentos solo seguros), opciones validadas. Con `Habilitado = false`: el falso fuera de Production; en Production, una implementación que no hace nada y el aviso "Sincronización con SharePoint deshabilitada". |
| 5. Ingesta | `459f8cd` | Worker con advisory lock; Perfiles, Viajes, Soportes y Reportes por delta; una transacción por elemento; snapshot del soporte y detección de ediciones sin reaccionar a las escrituras propias; planilla en borrador que bloquea la aprobación hasta revisarla. |
| 6. Lectura (1/2) | `c493a18` | Historial de versiones para detectar una foto reemplazada con el mismo nombre; rechazo de adjuntos con nombre repetido. |
| 6. Lectura (2/2) | `8d0d378` | QR de la DIAN (ZXing.Net + SkiaSharp), DV del NIT (módulo 11), Azure prebuilt como respaldo, fecha y número de factura, tope de 10 intentos y marcas (foto repetida, CUFE repetido, valor distinto, fecha fuera del viaje, lectura fallida). En Production la app no arranca sin Azure. |
| 7. Publicación | `00e0282` | Outbox en la misma transacción de cada operación; escritura solo de los campos que cambiaron (hash por campo); viajes saldados hace más de 30 días fuera; nunca datos de un conductor en elementos de otro; sincronización de Placas. |
| 8. Panel | `7436377` | Pestaña "Soportes" (aceptar con justificación si cambia el valor, rechazar con motivo, quién y cuándo), archivos servidos solo por id, revisión del borrador de la planilla en el procesador, "Reportes de conductores", cuenta de Microsoft 365 en la ficha del conductor e indicador de sincronización (solo Administrador). |
| 9. Punta a punta | `d09e5af` | `Fase2E2ETests`: los 9 pasos del documento en una sola prueba con el falso de SharePoint, el falso de Azure y PostgreSQL real. |
| Ajuste: soportes incompletos | `ac5f672` | Columna `Listo` (Sí/No, por defecto No) en Soportes: la ingesta ignora los soportes con `Listo = No` sin rechazarlos ni escribirles nada. `Listo` entra en la huella y el snapshot; pasar de No a Sí no cuenta como edición. La planilla sigue la misma regla con `EstadoApp = EnviadoARevision`. `Invoke-ScriptAnalyzer` sin hallazgos (PowerShell 7.6.10 como herramienta de dotnet en la Mac). |
| Ajuste: auditoría duplicada | este commit | `SoporteSospechoso` se audita una sola vez por elemento de SharePoint, aunque el elemento vuelva en el delta después del rechazo. |

Al cierre del ajuste de auditoría duplicada: backend 599/599 pruebas y frontend 150/150.

## Decisiones tomadas fuera del documento de la fase

### Seguridad y aislamiento
- El UPN se guarda en minúsculas y se enmascara (primera letra y dominio) salvo para el Administrador. La auditoría guarda los ids de objeto, no el UPN.
- El token de SharePoint solo se envía al host del sitio; los enlaces de delta solo se siguen si son de Graph; el cliente REST no sigue redirecciones.
- Los archivos se sirven por id de soporte o de viaje y de archivo, con `nosniff`, `inline` y `no-store`; la ruta del almacén nunca viene del cliente.
- La publicación elige los elementos por la relación del conductor en Postgres. Una prueba con dos conductores comprueba que no se cruzan datos.

### Integridad de los soportes
- El snapshot guarda solo los campos que escribe la app y los SHA-256 de los adjuntos.
- La huella `HuellaApp` reconoce las escrituras propias del backend. Si la huella no cambió pero el historial tiene una versión de un usuario posterior a la última procesada, el soporte se revisa igual.
- Los decimales se normalizan (18700, 18700.0 y 18700.00 son lo mismo) para no marcar ediciones falsas.
- Mismo SHA-256 en un mismo soporte o viaje: no se registra dos veces. En soportes distintos se permite y se marca "foto repetida" solo en el posterior.

### Planilla que llega de la app
- Queda en borrador (`Pendiente`). Aprobar el viaje con un borrador sin revisar responde 422.
- Se revisa abriéndola en el procesador de planillas; guardar reemplaza el borrador (mismo id) y lo deja aprobado. Una planilla ya revisada sigue respondiendo 409.
- Si el OCR falla, el viaje pasa a revisión sin planilla y la administración la carga desde el panel con la foto guardada.

### Sincronización y publicación
- Los fallos transitorios (429, 5xx, red) no avanzan el deltaLink; un 4xx sí avanza y queda auditado.
- La publicación escribe solo los campos que cambiaron, guardando el hash en la tabla `publicaciones_elementos` (aparte, para no tocar el `xmin` de viajes, soportes y reportes). Así no se gastan las 100 versiones de SharePoint, que son la evidencia de lo que hizo el conductor.
- `SaldoEstimado`: en esta fase sumaba solo soportes aceptados o leídos menos los traslados. **Desactualizado desde la Fase 3 (bloque 1):** ahora es la misma conciliación del cierre (soportes aceptados o leídos + porcentaje del flete + justificado − traslados). Ver `docs/fase3-estado.md`.
- Guardar una planilla también encola una publicación, porque cambia el estado del viaje que ve el conductor.

### Soportes incompletos (`Listo`)
- El falso crea los soportes con `Listo = No` si la prueba no lo da, como la columna de SharePoint; los ayudantes de las pruebas anteriores lo ponen en Sí.
- `Listo` ausente o con un valor que no se reconoce cuenta como No.
- Un snapshot guardado antes de que existiera `Listo` no tiene el campo; los campos que el snapshot no tiene no se comparan, para no marcar como editados los soportes viejos.
- Volver a poner `Listo = No` después de recibido sí cuenta como edición.

### Auditoría de soportes sospechosos
- Antes de auditar se busca una auditoría `SoporteSospechoso` cuyo detalle (jsonb) tenga el mismo `spItemId`. El rechazo en el elemento se sigue escribiendo en cada ciclo, porque solo escribe los campos que cambiaron.

### Lectura
- Paquetes con al menos dos semanas de publicados: Microsoft.Graph 6.10.0, Azure.Identity 1.21.0, Microsoft.Extensions.Http.Resilience 10.11.0, ZXing.Net 0.16.11, ZXing.Net.Bindings.SkiaSharp 0.16.25 y SkiaSharp 4.156.1 con los nativos `NoDependencies` (sin libfontconfig).
- El DV del NIT no existía en el dominio: se agregó `NitDian` con el algoritmo módulo 11 de la DIAN.
- Lo que trae el QR manda sobre lo que lee Azure. Un DV escrito que no coincide deja el QR incompleto.
- Azure no configurado: fuera de Production el soporte queda leído sin lectura; en Production la app no arranca.

### Otros
- Se corrigieron los mensajes en inglés del validador de "Abrir viaje" (origen, destino y cliente vacíos) y una prueba intermitente de placas repetidas de la Fase 1.
- En Windows, Smart App Control bloquea la DLL del backend para `dotnet-ef`; las migraciones se generan y verifican en un contenedor. Las pruebas del backend corren en Docker.

## Lo que falta

### Push y PR
El Bloque 9 está hecho (ver la tabla). Falta el push de la rama y la descripción del PR.

### Prueba en el tenant real
La corre una cuenta administradora siguiendo `infra/sharepoint/README.md`, sección "¿Alcanza `write` para editar elementos de otros usuarios?", pasos 1 a 7:

1. Con la cuenta de un conductor de prueba, crear un elemento en Viajes.
2. Conectarse como la app del backend con su certificado.
3. Leer los elementos por la REST de SharePoint (debe aparecer el del conductor).
4. Editar un campo del backend por la REST.
5. Leer el delta y editar un campo por Graph.
6. Como el conductor, confirmar que ve el campo escrito por el backend.
7. Como el conductor, reemplazar un adjunto por otro con el mismo nombre y comprobar que el historial de versiones registra la versión con el usuario.

Si los pasos 3 a 5 fallan con `write`, repetir con `-Rol manage`. Si el paso 7 no genera una versión, avisar: la detección de fotos reemplazadas dependería solo de la huella. Hasta terminar esta prueba, `SharePoint:Habilitado` queda en `false`.
