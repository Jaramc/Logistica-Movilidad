# Aprovisionamiento del sitio "Viajes" en SharePoint

Scripts para crear el sitio que usan los conductores desde la app de Power Apps y para registrar la app de Entra con la que el backend lo lee y lo escribe.

> **Los corre una cuenta administradora del tenant** (administración de SharePoint y de Entra), en su propio equipo. Nada de esta carpeta se ejecuta en el CI ni desde el backend.

| Script | Qué hace |
| --- | --- |
| `1-Crear-SitioViajes.ps1` | Sitio de comunicación, nivel de permiso "Conductor", grupos, listas y campos. Idempotente. |
| `2-Registrar-AppBackend.ps1` | App de Entra con certificado y `Sites.Selected` (Graph y SharePoint), con permiso solo sobre el sitio Viajes. |

## Requisitos

- PowerShell 7.4 o superior.
- PnP.PowerShell 3.x (al escribir esto, la versión estable es la 3.5.0):

  ```powershell
  Install-Module PnP.PowerShell -Scope CurrentUser
  ```

- **Una app propia de inicio de sesión interactivo para PnP.** Desde septiembre de 2024 PnP ya no trae una app compartida: cada tenant registra la suya una sola vez. Los cmdlets de permisos por sitio (`Grant-PnPEntraIDAppSitePermission` y compañía) llaman a Graph y necesitan `Sites.FullControl.All` delegado, así que pídelo explícitamente:

  ```powershell
  Register-PnPEntraIDAppForInteractiveLogin -ApplicationName 'PnP Viajes (administración)' `
      -Tenant contoso.onmicrosoft.com `
      -SharePointDelegatePermissions AllSites.FullControl `
      -GraphDelegatePermissions Sites.FullControl.All
  ```

  Guarda el client id que imprime. Los dos scripts lo leen de `-ClientIdPnP` o de la variable de entorno `ENTRAID_APP_ID`:

  ```powershell
  $env:ENTRAID_APP_ID = '<client id de la app de PnP>'
  ```

  Esta app es solo para la persona que administra. **No es la app del backend.**

## 1. Crear el sitio

```powershell
./1-Crear-SitioViajes.ps1 `
    -UrlTenant https://contoso.sharepoint.com `
    -UrlSitio https://contoso.sharepoint.com/sites/Viajes `
    -CorreoAdministracion admin1@contoso.com, admin2@contoso.com `
    -CorreoConductores conductor1@ejemplo.com, conductor2@ejemplo.com
```

Qué deja:

- **Sitio de comunicación "Viajes"**, sin grupo de Microsoft 365 (así no hay "miembros" que vean todo).
- **Nivel de permiso "Conductor"**: copia de *Colaborar* sin *Eliminar elementos* ni *Eliminar versiones*. Se busca por tipo y no por nombre, así funciona en sitios en español o en inglés.
- **Grupos**: "Administración" con Control total y "Conductores" con el nivel "Conductor". Los grupos predeterminados de Visitantes y Miembros deben quedar vacíos. El script **no saca a nadie**: si encuentra miembros, avisa.
- **Listas** (nombre interno sin tildes ni espacios, en `Lists/<Nombre>`):

| Lista | Campos de la app | Campos del backend | Adjuntos | Solo elementos propios |
| --- | --- | --- | --- | --- |
| Placas | `Title` (placa) | — (la llena el backend) | No | No: los conductores solo leen |
| Viajes | `Placa` (búsqueda), `Origen`, `Destino`, `Cliente`, `Manifiesto`, `Flete`, `AnticipoDeclarado`, `FechaInicio`, `FechaFin`, `EstadoApp` | `IdSistema`, `EstadoSistema`, `Semaforo`, `SaldoEstimado`, `TrasladosResumen`, `MensajeSistema` | Sí (foto de la planilla) | Sí |
| Soportes | `Viaje` (búsqueda), `Tipo`, `ValorConductor`, `Categoria`, `Nota`, `NombreVendedor`, `DocumentoVendedor`, `CelularVendedor`, `CapturadoEn`, `Listo` (Sí/No, por defecto No) | `IdSistema`, `EstadoSistema`, `ValorLeido`, `ProveedorLeido`, `MotivoRechazo` | Sí (fotos) | Sí |
| Perfiles | — (la app crea uno por conductor) | `IdSistema`, `SaldoActual`, `SaldoTexto`, `UltimosMovimientos`, `ActualizadoEn` | No | Sí |
| Reportes | `Tipo`, `Viaje` (búsqueda), `Valor`, `Fecha`, `Nota` | `EstadoSistema`, `Respuesta` | No | Sí |

En Viajes, Soportes, Perfiles y Reportes: *Leer solo los elementos creados por el usuario* y *Crear elementos y editar los creados por el usuario*, historial de versiones (solo versiones principales, límite 100), sin borradores y sin aprobación de contenido. Las monedas quedan en pesos colombianos sin decimales.

### Si un conductor edita un elemento ajeno

La configuración de arriba ("editar solo los creados por el usuario") debería impedirlo, pero el backend no depende de ella.
Antes de procesar un cambio en Viajes, Soportes, Reportes o Perfiles, revisa el historial de versiones desde la última
procesada (tabla `versiones_sharepoint_procesadas`). Si alguna versión la hizo un usuario distinto del creador
(`createdBy`), el cambio no se procesa, aunque el dueño haya editado encima. Cada una de esas versiones se audita una sola
vez como `EdicionAjenaSharePoint`, con el elemento, el creador y quien editó; si es un soporte, también como
`SoporteSospechoso`. Las escrituras del backend (versiones sin usuario) no cuentan.

**Elemento detenido.** El dueño ve en su elemento: "Este elemento tiene un cambio que no hiciste. La administración lo está
revisando." El aviso va en `MensajeSistema` (Viajes), `MotivoRechazo` (Soportes), `SaldoTexto` (Perfiles) o `Respuesta`
(Reportes), que son los campos que cada lista ya tiene. Un Administrador lo ve en el panel, en "Elementos detenidos", y lo
libera con un comentario (`POST /api/sharepoint/detenidos/{lista}/{itemId}/liberar`). El siguiente ciclo procesa el **estado
actual** del elemento, con el cambio ajeno incluido si nadie lo deshizo: antes de liberar hay que corregirlo en SharePoint.
Si hay otra edición ajena después de las revisadas, se vuelve a detener.

**Por optimizar si crece el volumen.** El historial de versiones se pide a Graph por cada elemento que llega en el delta,
también cuando el cambio fue del propio backend. Es una llamada más por elemento y por ciclo.

**Límite.** Las listas guardan 100 versiones: una edición ajena que ya salió del historial no se puede detectar.

### Cómo debe guardar la app (fotos en dos pasos)

En Power Apps, el formulario guarda primero los campos del elemento y después sube los adjuntos. Si el backend leyera el elemento en medio, vería un soporte sin fotos o con solo una parte. Por eso la app marca el final con un segundo guardado:

- **Soportes.** El primer guardado crea el elemento con `Listo = No` (el valor por defecto) y sube las fotos. Cuando el formulario terminó de subirlas todas, la app hace un segundo guardado que pone `Listo = Sí`. Mientras esté en No, el backend no procesa el soporte: no lo rechaza ni le escribe nada. Lo procesa en el primer ciclo después de que pase a Sí. Ese paso de No a Sí no cuenta como edición. Cualquier cambio posterior (otra foto, otro valor, o volver a No) sí se marca como `EditadoDespuesDeEnviar`.
- **Planilla del viaje.** Igual: primero se sube la foto de la planilla como adjunto del viaje con `EstadoApp = Abierto`, y solo cuando la foto ya subió, un segundo guardado pone `EstadoApp = EnviadoARevision`. El backend solo envía el viaje a revisión con ese valor. Si llega sin foto, avisa en `MensajeSistema` y no cambia el estado.

Las opciones de `Categoria` son las 16 categorías canónicas del sistema (`LogisticaBackend/Domain/Services/ConceptoNormalizer.cs`). Si cambian allá, cámbialas en el script y en la lista.

Al final imprime los comandos `dotnet user-secrets set` con el id del sitio (en el formato de Graph: `{host},{id de la colección},{id del web}`) y el id de cada lista. Córrelos en la carpeta `LogisticaBackend`.

## 2. Registrar la app del backend

```powershell
./2-Registrar-AppBackend.ps1 `
    -Tenant contoso.onmicrosoft.com `
    -UrlSitio https://contoso.sharepoint.com/sites/Viajes `
    -NombreApp 'Logistica Backend' `
    -CarpetaCertificado C:\certificados\logistica
```

- Registra la app con permisos **de aplicación** `Sites.Selected` en Microsoft Graph **y** en SharePoint, y genera el certificado (`.pfx` y `.cer`, válido por 2 años) en `-CarpetaCertificado`. El script se niega a seguir si esa carpeta está dentro de un repositorio git.
- Te pide dar el **consentimiento de administrador** y espera a que lo confirmes.
- Concede el rol indicado (`-Rol`, por defecto `write`) **solo sobre el sitio Viajes**. `Sites.Selected` sin esta concesión no da acceso a ningún sitio.
- Imprime el tenant id, el client id y la huella del certificado como comandos de user-secrets.

Para cambiar solo el rol de una app que ya existe, pasa su client id. Así no registra otra app ni genera otro certificado:

```powershell
./2-Registrar-AppBackend.ps1 -Tenant contoso.onmicrosoft.com `
    -UrlSitio https://contoso.sharepoint.com/sites/Viajes `
    -NombreApp 'Logistica Backend' -CarpetaCertificado C:\certificados\logistica `
    -Rol manage -ClientId <client id del backend>
```

### Por qué hace falta certificado

El backend usa Microsoft Graph para elementos, cambios (delta) y actualización de campos, y la API REST de SharePoint (`/_api/web/lists(guid'…')/items({id})/AttachmentFiles`) para descargar adjuntos, porque Graph no maneja adjuntos de listas. En modo aplicación, SharePoint (REST y CSOM) **solo acepta tokens pedidos con certificado**. Con secreto de cliente responde 401 aunque la app tenga los permisos. Por eso la app no tiene secreto.

- [Granting access via Entra ID App-Only (Microsoft Learn)](https://learn.microsoft.com/en-us/sharepoint/dev/solution-guidance/security-apponly-azuread)
- [Avoiding access errors with SharePoint app-only access (Microsoft Tech Community)](https://techcommunity.microsoft.com/blog/microsoftmissioncriticalblog/avoiding-access-errors-with-sharepoint-app-only-access/4459761)

### ¿Alcanza `write` para editar elementos de otros usuarios?

**Lo que dice la documentación.** Microsoft describe los roles de `Sites.Selected` así ([Understanding Resource Specific Consent for Microsoft Graph and SharePoint Online](https://learn.microsoft.com/en-us/sharepoint/dev/sp-add-ins-modernize/understanding-rsc-for-msgraph-and-sharepoint-online)):

> - *write: provides the ability to read and modify the metadata and contents of the item.*
> - *manage: provides the ability to read and modify the metadata and contents of the item and to manage the site.*
> - *fullcontrol: provides full control on the site and its content.*

**Lo que no dice.** No encontré documentación de Microsoft que explique qué permisos de SharePoint recibe la app con cada rol, ni si `write` se salta la configuración *Leer/editar solo los elementos creados por el usuario*. En SharePoint, quien tiene permisos de administración de listas (como Control total) ve y edita todos los elementos aunque esa configuración esté activa. Que `write` traiga o no esos permisos es justo lo que no está documentado. Hay reportes de la comunidad en los dos sentidos, así que **hay que probarlo en el tenant** antes de poner el backend en marcha:

[Use Sites.Selected Permission with FullControl rather than Write or Read (Leon Armston)](https://www.leonarmston.com/2022/02/use-sites-selected-permission-with-fullcontrol-rather-than-write-or-read/)

**Cómo probarlo** (después de correr los dos scripts con `-Rol write`):

1. Con la cuenta de un conductor de prueba (por ejemplo `conductor1@ejemplo.com`), crea un elemento en **Viajes** desde el navegador o desde la app.
2. Conéctate **como la app del backend** con su certificado:

   ```powershell
   Connect-PnPOnline -Url https://contoso.sharepoint.com/sites/Viajes `
       -ClientId <client id del backend> -Tenant contoso.onmicrosoft.com `
       -CertificatePath C:\certificados\logistica\<archivo>.pfx
   ```

3. **Lectura por SharePoint** (lo que usa la descarga de adjuntos):

   ```powershell
   Get-PnPListItem -List Viajes | Select-Object Id, @{n='Autor';e={$_['Author'].Email}}
   ```

   Debe aparecer el elemento del conductor. Si la lista sale vacía, la app solo ve sus propios elementos.

4. **Edición por SharePoint:**

   ```powershell
   Set-PnPListItem -List Viajes -Identity <id> -Values @{ MensajeSistema = 'prueba de permisos' }
   ```

5. **Lectura y edición por Graph** (lo que usan la sincronización y la publicación):

   ```powershell
   $sitio = '<SharePoint:SitioId>'; $lista = '<SharePoint:Listas:Viajes>'
   Invoke-PnPGraphMethod -Url "v1.0/sites/$sitio/lists/$lista/items/delta?expand=fields" -Method Get
   Invoke-PnPGraphMethod -Url "v1.0/sites/$sitio/lists/$lista/items/<id>/fields" -Method Patch `
       -Content @{ MensajeSistema = 'prueba de permisos (Graph)' }
   ```

6. Como el conductor, abre el elemento y confirma que ve `MensajeSistema`.
7. **Historial de versiones** (lo usa la sincronización para no confundir sus propias escrituras con las del conductor). Como el conductor, reemplaza un adjunto por otro con el mismo nombre; luego, como la app:

   ```powershell
   Invoke-PnPGraphMethod -Url "v1.0/sites/$sitio/lists/$lista/items/<id>/versions" -Method Get
   ```

   La versión más reciente debe tener `lastModifiedBy.user` con el conductor. Si el cambio de adjunto no generara una versión, avísale a quien mantiene el backend: la detección de fotos reemplazadas con el mismo nombre dependería solo de la huella.

**Si los pasos 3 a 5 funcionan**, `write` alcanza y se queda así (menor privilegio). **Si alguno falla** (lista vacía, 403 o *Access denied*), vuelve a correr el script 2 con `-Rol manage -ClientId <client id del backend>` y repite la prueba. Si `manage` tampoco alcanza, la siguiente opción es `fullcontrol`. Piénsalo antes de usarla, porque le daría a la app control de los permisos del sitio.

Al terminar, borra el valor de prueba de `MensajeSistema`.

## Después de los scripts

1. Corre en `LogisticaBackend` los comandos `dotnet user-secrets set …` que imprimieron los dos scripts.
2. Deja `SharePoint:Habilitado` en `false` hasta terminar la prueba de permisos. Con `false` el backend usa un falso en memoria y no llama a Microsoft.
3. Guarda el `.pfx` donde el backend lo pueda leer (fuera del repo) o impórtalo en el almacén de certificados del servidor y usa la huella.
4. El certificado vence a los 2 años: anota la fecha que imprime el script 2.
