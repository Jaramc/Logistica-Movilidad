#Requires -Version 7.4
#Requires -Modules PnP.PowerShell

<#
.SYNOPSIS
    Crea (o completa) el sitio de comunicación "Viajes" con sus permisos y listas.

.DESCRIPTION
    Idempotente: lo que ya existe se deja como está y el script sigue con lo que falta.
    No borra nada, no quita permisos existentes ni saca miembros de los grupos.

    Al final imprime el id del sitio y el id de cada lista como comandos de user-secrets.

.PARAMETER UrlTenant
    URL raíz del tenant, por ejemplo https://contoso.sharepoint.com
    (el script deriva la del centro de administración: https://contoso-admin.sharepoint.com).

.PARAMETER UrlSitio
    URL del sitio a crear, por ejemplo https://contoso.sharepoint.com/sites/Viajes

.PARAMETER CorreoAdministracion
    Cuentas que entran al grupo "Administración" (Control total).

.PARAMETER CorreoConductores
    Cuentas que entran al grupo "Conductores" (nivel "Conductor").

.PARAMETER ClientIdPnP
    Client id de la app de inicio de sesión interactivo de PnP
    (Register-PnPEntraIDAppForInteractiveLogin). Por defecto, $env:ENTRAID_APP_ID.

.EXAMPLE
    ./1-Crear-SitioViajes.ps1 -UrlTenant https://contoso.sharepoint.com `
        -UrlSitio https://contoso.sharepoint.com/sites/Viajes `
        -CorreoAdministracion admin@contoso.com `
        -CorreoConductores conductor1@ejemplo.com, conductor2@ejemplo.com
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^https://[a-zA-Z0-9-]+\.sharepoint\.com/?$')]
    [string] $UrlTenant,

    [Parameter(Mandatory)]
    [ValidatePattern('^https://[a-zA-Z0-9-]+\.sharepoint\.com/sites/[A-Za-z0-9_-]+/?$')]
    [string] $UrlSitio,

    [Parameter(Mandatory)]
    [string[]] $CorreoAdministracion,

    [string[]] $CorreoConductores = @(),

    [string] $ClientIdPnP = $env:ENTRAID_APP_ID
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$InformationPreference = 'Continue'

if ([string]::IsNullOrWhiteSpace($ClientIdPnP)) {
    throw 'Falta el client id de la app de inicio de sesión de PnP. Pásalo con -ClientIdPnP o en $env:ENTRAID_APP_ID (ver README).'
}

$UrlTenant = $UrlTenant.TrimEnd('/')
$UrlSitio = $UrlSitio.TrimEnd('/')
$UrlAdmin = $UrlTenant -replace '^https://([^.]+)\.sharepoint\.com$', 'https://$1-admin.sharepoint.com'

$NombreGrupoAdministracion = 'Administración'
$NombreGrupoConductores = 'Conductores'
$NombreNivelConductor = 'Conductor'
$LcidPesoColombiano = 9226 # es-CO: moneda en pesos

# Categorías canónicas del sistema (Domain/Services/ConceptoNormalizer.cs). Si cambian allá, cambian aquí.
$Categorias = @(
    'PEAJES', 'PORCENTAJE', 'COMISION', 'PARQUEO', 'ACPM', 'ENGRASE', 'TENSIONADA', 'ASEO',
    'LLANTAS', 'UREA', 'CARGUE', 'DESCARGUE', 'CARROSADA', 'DESCARROSADA', 'PAPELERIA', 'OTROS'
)

function Write-Paso([string] $Mensaje) {
    Write-Information "==> $Mensaje"
}

function Get-XmlEscapado([string] $Texto) {
    return [System.Security.SecurityElement]::Escape($Texto)
}

function Add-CampoSiFalta {
    <# Crea el campo en la lista a partir de su XML si no existe ya un campo con ese nombre interno. #>
    param(
        [Parameter(Mandatory)] [string] $Lista,
        [Parameter(Mandatory)] [string] $NombreInterno,
        [Parameter(Mandatory)] [string] $Tipo,
        [string] $NombreVisible = $NombreInterno,
        [string] $Atributos = '',
        [string] $Hijos = ''
    )

    $existente = Get-PnPField -List $Lista -Identity $NombreInterno -ErrorAction SilentlyContinue
    if ($existente) {
        Write-Verbose "  campo $Lista.$NombreInterno ya existe"
        return
    }

    $id = [guid]::NewGuid().ToString('B')
    $visible = Get-XmlEscapado $NombreVisible
    $xml = "<Field Type=`"$Tipo`" ID=`"$id`" Name=`"$NombreInterno`" StaticName=`"$NombreInterno`" DisplayName=`"$visible`" $Atributos>$Hijos</Field>"
    Add-PnPFieldFromXml -List $Lista -FieldXml $xml | Out-Null

    # Mostrar el campo en la vista predeterminada
    $vista = Get-PnPView -List $Lista | Where-Object { $_.DefaultView } | Select-Object -First 1
    if ($vista -and ($vista.ViewFields -notcontains $NombreInterno)) {
        $campos = @($vista.ViewFields) + $NombreInterno
        Set-PnPView -List $Lista -Identity $vista.Id -Fields $campos | Out-Null
    }
    Write-Information "  + campo $Lista.$NombreInterno ($Tipo)"
}

function Add-CampoTexto([string] $Lista, [string] $Nombre) {
    Add-CampoSiFalta -Lista $Lista -NombreInterno $Nombre -Tipo 'Text' -Atributos 'MaxLength="255"'
}

function Add-CampoNota([string] $Lista, [string] $Nombre) {
    # Multilínea en texto plano (sin formato enriquecido ni anexar cambios)
    Add-CampoSiFalta -Lista $Lista -NombreInterno $Nombre -Tipo 'Note' -Atributos 'NumLines="6" RichText="FALSE" RichTextMode="Compatible" AppendOnly="FALSE"'
}

function Add-CampoMoneda([string] $Lista, [string] $Nombre) {
    Add-CampoSiFalta -Lista $Lista -NombreInterno $Nombre -Tipo 'Currency' -Atributos "LCID=`"$LcidPesoColombiano`" Decimals=`"0`""
}

function Add-CampoNumero([string] $Lista, [string] $Nombre) {
    Add-CampoSiFalta -Lista $Lista -NombreInterno $Nombre -Tipo 'Number' -Atributos 'Decimals="0"'
}

function Add-CampoFecha([string] $Lista, [string] $Nombre, [switch] $ConHora) {
    $formato = if ($ConHora) { 'DateTime' } else { 'DateOnly' }
    Add-CampoSiFalta -Lista $Lista -NombreInterno $Nombre -Tipo 'DateTime' -Atributos "Format=`"$formato`""
}

function Add-CampoSiNo([string] $Lista, [string] $Nombre, [bool] $PorDefecto = $false) {
    $valor = if ($PorDefecto) { '1' } else { '0' }
    Add-CampoSiFalta -Lista $Lista -NombreInterno $Nombre -Tipo 'Boolean' -Hijos "<Default>$valor</Default>"
}

function Add-CampoOpcion([string] $Lista, [string] $Nombre, [string[]] $Opciones) {
    $choices = ($Opciones | ForEach-Object { "<CHOICE>$(Get-XmlEscapado $_)</CHOICE>" }) -join ''
    Add-CampoSiFalta -Lista $Lista -NombreInterno $Nombre -Tipo 'Choice' -Atributos 'Format="Dropdown" FillInChoice="FALSE"' -Hijos "<CHOICES>$choices</CHOICES>"
}

function Add-CampoBusqueda([string] $Lista, [string] $Nombre, [string] $ListaDestino) {
    $destino = Get-PnPList -Identity $ListaDestino
    Add-CampoSiFalta -Lista $Lista -NombreInterno $Nombre -Tipo 'Lookup' -Atributos "List=`"$($destino.Id.ToString('B'))`" ShowField=`"Title`""
}

function Add-ListaSiFalta {
    param(
        [Parameter(Mandatory)] [string] $Nombre,
        [switch] $ConAdjuntos,
        [switch] $SoloElementosPropios
    )

    $lista = Get-PnPList -Identity "Lists/$Nombre" -ErrorAction SilentlyContinue
    if (-not $lista) {
        # La URL Lists/<Nombre> fija el nombre interno sin tildes ni espacios
        $lista = New-PnPList -Title $Nombre -Url "Lists/$Nombre" -Template GenericList -OnQuickLaunch
        Write-Information "  + lista $Nombre"
    }
    else {
        Write-Verbose "  lista $Nombre ya existe"
    }

    $ajustes = @{
        Identity            = $lista
        EnableAttachments   = [bool] $ConAdjuntos
        EnableVersioning    = $true
        MajorVersions       = 100
        EnableMinorVersions = $false # sin borradores
        EnableModeration    = $false
        ForceCheckout       = $false
    }
    if ($SoloElementosPropios) {
        # Configuración avanzada > Permisos de nivel de elemento:
        #   Leer solo los elementos creados por el usuario / Crear elementos y editar los creados por el usuario
        $ajustes.ReadSecurity = 2
        $ajustes.WriteSecurity = 2
    }
    Set-PnPList @ajustes | Out-Null
    return Get-PnPList -Identity "Lists/$Nombre"
}

function Add-MiembrosGrupo([string] $Grupo, [string[]] $Correos) {
    $actuales = @(Get-PnPGroupMember -Group $Grupo |
            Where-Object { -not [string]::IsNullOrEmpty($_.Email) } |
            ForEach-Object { $_.Email.ToLowerInvariant() })
    foreach ($correo in $Correos) {
        if ($actuales -contains $correo.ToLowerInvariant()) {
            Write-Verbose "  $correo ya está en $Grupo"
            continue
        }
        Add-PnPGroupMember -Group $Grupo -EmailAddress $correo
        Write-Information "  + $correo en $Grupo"
    }
}

# ---------------------------------------------------------------------------
Write-Paso "Conectando al centro de administración ($UrlAdmin)"
Connect-PnPOnline -Url $UrlAdmin -Interactive -ClientId $ClientIdPnP

Write-Paso 'Sitio de comunicación "Viajes"'
$sitio = Get-PnPTenantSite -Identity $UrlSitio -ErrorAction SilentlyContinue
if (-not $sitio) {
    # Sitio de comunicación: no crea grupo de Microsoft 365, así no hay "miembros" que vean todo.
    New-PnPSite -Type CommunicationSite -Title 'Viajes' -Url $UrlSitio -Lcid 3082 | Out-Null
    Write-Information "  + sitio $UrlSitio"
}
else {
    Write-Verbose "  el sitio $UrlSitio ya existe (plantilla $($sitio.Template))"
    if ($sitio.Template -like 'GROUP*') {
        Write-Warning "El sitio existente está conectado a un grupo de Microsoft 365. Sus miembros podrían ver contenido; revísalo."
    }
}

Write-Paso "Conectando al sitio ($UrlSitio)"
Connect-PnPOnline -Url $UrlSitio -Interactive -ClientId $ClientIdPnP

# Los nombres de los niveles de permiso están traducidos según el idioma del sitio
# ("Colaborar" / "Contribute"), así que se buscan por su tipo y no por su nombre.
$roles = Get-PnPRoleDefinition
$rolColaborar = $roles | Where-Object { $_.RoleTypeKind -eq 'Contributor' } | Select-Object -First 1
$rolControlTotal = $roles | Where-Object { $_.RoleTypeKind -eq 'Administrator' } | Select-Object -First 1
$rolLectura = $roles | Where-Object { $_.RoleTypeKind -eq 'Reader' } | Select-Object -First 1

Write-Paso 'Nivel de permiso "Conductor" (Colaborar sin eliminar elementos ni versiones)'
if (-not ($roles | Where-Object { $_.Name -eq $NombreNivelConductor })) {
    Add-PnPRoleDefinition -RoleName $NombreNivelConductor -Clone $rolColaborar `
        -Exclude DeleteListItems, DeleteVersions `
        -Description 'Colaborar sin eliminar elementos ni versiones. Lo usan los conductores desde la app.' | Out-Null
    Write-Information "  + nivel $NombreNivelConductor"
}

Write-Paso 'Grupos'
foreach ($grupo in @(
        @{ Nombre = $NombreGrupoAdministracion; Rol = $rolControlTotal.Name; Descripcion = 'Administración: ve y gestiona todo el sitio.' },
        @{ Nombre = $NombreGrupoConductores; Rol = $NombreNivelConductor; Descripcion = 'Conductores: solo ven y editan los elementos que crean.' }
    )) {
    if (-not (Get-PnPGroup -Identity $grupo.Nombre -ErrorAction SilentlyContinue)) {
        New-PnPGroup -Title $grupo.Nombre -Description $grupo.Descripcion | Out-Null
        Write-Information "  + grupo $($grupo.Nombre)"
    }
    Set-PnPGroupPermissions -Identity $grupo.Nombre -AddRole $grupo.Rol | Out-Null
}
Add-MiembrosGrupo -Grupo $NombreGrupoAdministracion -Correos $CorreoAdministracion
Add-MiembrosGrupo -Grupo $NombreGrupoConductores -Correos $CorreoConductores

# Los grupos predeterminados del sitio deben quedar vacíos. El script no saca a nadie: solo avisa.
foreach ($predeterminado in @(
        @{ Etiqueta = 'Visitantes'; Grupo = (Get-PnPGroup -AssociatedVisitorGroup -ErrorAction SilentlyContinue) },
        @{ Etiqueta = 'Miembros'; Grupo = (Get-PnPGroup -AssociatedMemberGroup -ErrorAction SilentlyContinue) }
    )) {
    if ($predeterminado.Grupo) {
        $miembros = @(Get-PnPGroupMember -Group $predeterminado.Grupo.Title)
        if ($miembros.Count -gt 0) {
            Write-Warning "El grupo de $($predeterminado.Etiqueta) ($($predeterminado.Grupo.Title)) tiene $($miembros.Count) miembro(s). Debe quedar vacío: revísalo a mano."
        }
    }
}

Write-Paso 'Listas'

# Placas: lectura para todos (los conductores no la editan). La carga el backend.
$listaPlacas = Add-ListaSiFalta -Nombre 'Placas'
if (-not (Get-PnPProperty -ClientObject $listaPlacas -Property HasUniqueRoleAssignments)) {
    Set-PnPList -Identity $listaPlacas -BreakRoleInheritance -CopyRoleAssignments | Out-Null
}
try {
    # Al romper la herencia los conductores conservan "Conductor"; en Placas solo leen.
    Set-PnPListPermission -Identity $listaPlacas -Group $NombreGrupoConductores -RemoveRole $NombreNivelConductor
}
catch {
    Write-Verbose "  Conductores no tenía el nivel $NombreNivelConductor en Placas"
}
Set-PnPListPermission -Identity $listaPlacas -Group $NombreGrupoConductores -AddRole $rolLectura.Name

# Viajes
$listaViajes = Add-ListaSiFalta -Nombre 'Viajes' -ConAdjuntos -SoloElementosPropios
Add-CampoBusqueda -Lista 'Viajes' -Nombre 'Placa' -ListaDestino 'Lists/Placas'
foreach ($c in 'Origen', 'Destino', 'Cliente', 'Manifiesto') { Add-CampoTexto 'Viajes' $c }
foreach ($c in 'Flete', 'AnticipoDeclarado') { Add-CampoMoneda 'Viajes' $c }
foreach ($c in 'FechaInicio', 'FechaFin') { Add-CampoFecha 'Viajes' $c }
Add-CampoOpcion -Lista 'Viajes' -Nombre 'EstadoApp' -Opciones @('Abierto', 'EnviadoARevision')
# Campos que escribe el backend
Add-CampoNumero 'Viajes' 'IdSistema'
foreach ($c in 'EstadoSistema', 'Semaforo', 'MensajeSistema') { Add-CampoTexto 'Viajes' $c }
Add-CampoMoneda 'Viajes' 'SaldoEstimado'
Add-CampoNota 'Viajes' 'TrasladosResumen'

# Soportes
$listaSoportes = Add-ListaSiFalta -Nombre 'Soportes' -ConAdjuntos -SoloElementosPropios
Add-CampoBusqueda -Lista 'Soportes' -Nombre 'Viaje' -ListaDestino 'Lists/Viajes'
Add-CampoOpcion -Lista 'Soportes' -Nombre 'Tipo' -Opciones @('FacturaElectronica', 'TiquetePeaje', 'ReciboPOS', 'ReciboInformal')
Add-CampoMoneda 'Soportes' 'ValorConductor'
Add-CampoOpcion -Lista 'Soportes' -Nombre 'Categoria' -Opciones $Categorias
foreach ($c in 'Nota', 'NombreVendedor', 'DocumentoVendedor', 'CelularVendedor') { Add-CampoTexto 'Soportes' $c }
Add-CampoFecha 'Soportes' 'CapturadoEn' -ConHora
# La app lo pone en Sí en un segundo guardado, cuando ya subieron todas las fotos.
Add-CampoSiNo 'Soportes' 'Listo'
# Campos que escribe el backend
Add-CampoNumero 'Soportes' 'IdSistema'
foreach ($c in 'EstadoSistema', 'ProveedorLeido', 'MotivoRechazo') { Add-CampoTexto 'Soportes' $c }
Add-CampoMoneda 'Soportes' 'ValorLeido'

# Perfiles: la app crea uno por conductor; todos los campos los escribe el backend
$listaPerfiles = Add-ListaSiFalta -Nombre 'Perfiles' -SoloElementosPropios
Add-CampoNumero 'Perfiles' 'IdSistema'
Add-CampoMoneda 'Perfiles' 'SaldoActual'
Add-CampoTexto 'Perfiles' 'SaldoTexto'
Add-CampoNota 'Perfiles' 'UltimosMovimientos'
Add-CampoFecha 'Perfiles' 'ActualizadoEn' -ConHora

# Reportes
$listaReportes = Add-ListaSiFalta -Nombre 'Reportes' -SoloElementosPropios
Add-CampoOpcion -Lista 'Reportes' -Nombre 'Tipo' -Opciones @('TrasladoFaltante', 'Otro')
Add-CampoBusqueda -Lista 'Reportes' -Nombre 'Viaje' -ListaDestino 'Lists/Viajes'
Add-CampoMoneda 'Reportes' 'Valor'
Add-CampoFecha 'Reportes' 'Fecha'
Add-CampoTexto 'Reportes' 'Nota'
# Campos que escribe el backend
Add-CampoTexto 'Reportes' 'EstadoSistema'
Add-CampoNota 'Reportes' 'Respuesta'

# ---------------------------------------------------------------------------
Write-Paso 'Identificadores para user-secrets (pégalos en la carpeta LogisticaBackend)'
$site = Get-PnPSite -Includes Id
$web = Get-PnPWeb -Includes Id
$hostSitio = ([uri] $UrlSitio).Host
# Id de sitio en el formato de Microsoft Graph: {host},{id de la colección},{id del web}
$idSitioGraph = "$hostSitio,$($site.Id),$($web.Id)"

$secretos = [ordered] @{
    'SharePoint:SitioUrl'        = $UrlSitio
    'SharePoint:SitioId'         = $idSitioGraph
    'SharePoint:Listas:Placas'   = $listaPlacas.Id.ToString()
    'SharePoint:Listas:Viajes'   = $listaViajes.Id.ToString()
    'SharePoint:Listas:Soportes' = $listaSoportes.Id.ToString()
    'SharePoint:Listas:Perfiles' = $listaPerfiles.Id.ToString()
    'SharePoint:Listas:Reportes' = $listaReportes.Id.ToString()
}
foreach ($clave in $secretos.Keys) {
    Write-Output "dotnet user-secrets set `"$clave`" `"$($secretos[$clave])`""
}
