#Requires -Version 7.4
#Requires -Modules PnP.PowerShell

<#
.SYNOPSIS
    Registra la app de Entra del backend (certificado + Sites.Selected) y le da acceso solo al sitio Viajes.

.DESCRIPTION
    1. Register-PnPEntraIDApp con permisos de aplicación Sites.Selected en Microsoft Graph y en
       SharePoint, generando el certificado (.pfx y .cer) en -CarpetaCertificado.
    2. Recuerda dar el consentimiento de administrador.
    3. Concede el rol indicado (-Rol) sobre el sitio Viajes y nada más.
    4. Imprime el tenant id, el client id y la huella del certificado.

    Para cambiar solo el rol de una app ya registrada (por ejemplo, pasar de write a manage),
    vuelve a correrlo con -ClientId: así no registra otra app ni genera otro certificado.

.PARAMETER Tenant
    Dominio del tenant, por ejemplo contoso.onmicrosoft.com

.PARAMETER UrlSitio
    URL del sitio Viajes, por ejemplo https://contoso.sharepoint.com/sites/Viajes

.PARAMETER NombreApp
    Nombre de la app en Entra, por ejemplo "Logistica Backend".

.PARAMETER CarpetaCertificado
    Carpeta FUERA del repositorio donde quedan el .pfx y el .cer.

.PARAMETER Rol
    Rol sobre el sitio: read, write, manage o fullcontrol. Por defecto write.

.PARAMETER ClientId
    Si se pasa, no registra nada: solo concede o cambia el rol de esa app sobre el sitio.

.PARAMETER ClientIdPnP
    Client id de la app de inicio de sesión interactivo de PnP. Por defecto, $env:ENTRAID_APP_ID.

.EXAMPLE
    ./2-Registrar-AppBackend.ps1 -Tenant contoso.onmicrosoft.com `
        -UrlSitio https://contoso.sharepoint.com/sites/Viajes `
        -NombreApp 'Logistica Backend' -CarpetaCertificado C:\certificados\logistica

.EXAMPLE
    # Subir el rol de una app ya registrada
    ./2-Registrar-AppBackend.ps1 -Tenant contoso.onmicrosoft.com `
        -UrlSitio https://contoso.sharepoint.com/sites/Viajes `
        -NombreApp 'Logistica Backend' -CarpetaCertificado C:\certificados\logistica `
        -Rol manage -ClientId 00000000-0000-0000-0000-000000000000
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $Tenant,

    [Parameter(Mandatory)]
    [ValidatePattern('^https://[a-zA-Z0-9-]+\.sharepoint\.com/sites/[A-Za-z0-9_-]+/?$')]
    [string] $UrlSitio,

    [Parameter(Mandatory)]
    [string] $NombreApp,

    [Parameter(Mandatory)]
    [string] $CarpetaCertificado,

    [ValidateSet('read', 'write', 'manage', 'fullcontrol')]
    [string] $Rol = 'write',

    [guid] $ClientId,

    [string] $ClientIdPnP = $env:ENTRAID_APP_ID
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$InformationPreference = 'Continue'

if ([string]::IsNullOrWhiteSpace($ClientIdPnP)) {
    throw 'Falta el client id de la app de inicio de sesión de PnP. Pásalo con -ClientIdPnP o en $env:ENTRAID_APP_ID (ver README).'
}

$UrlSitio = $UrlSitio.TrimEnd('/')
$UrlTenant = ([uri] $UrlSitio).GetLeftPart([System.UriPartial]::Authority)
$RutaCertificado = [System.IO.Path]::GetFullPath($CarpetaCertificado)

# El certificado nunca debe quedar dentro de un repositorio git.
$carpeta = $RutaCertificado
while ($carpeta) {
    if (Test-Path -LiteralPath (Join-Path $carpeta '.git')) {
        throw "La carpeta del certificado ($RutaCertificado) está dentro de un repositorio git ($carpeta). Usa una carpeta fuera del repo."
    }
    $carpeta = Split-Path -Parent $carpeta
}

# Grant/Set-PnPEntraIDAppSitePermission usan PascalCase.
$Permiso = @{ read = 'Read'; write = 'Write'; manage = 'Manage'; fullcontrol = 'FullControl' }[$Rol]

function Write-Paso([string] $Mensaje) {
    Write-Information "==> $Mensaje"
}

function Get-ValorResultado($Resultado, [string[]] $Nombres) {
    <# Register-PnPEntraIDApp no documenta la forma de su resultado: se busca por varios nombres posibles. #>
    foreach ($nombre in $Nombres) {
        if ($Resultado -is [System.Collections.IDictionary] -and $Resultado.Contains($nombre)) {
            return $Resultado[$nombre]
        }
        $propiedad = $Resultado.PSObject.Properties[$nombre]
        if ($propiedad) { return $propiedad.Value }
    }
    return $null
}

# ---------------------------------------------------------------------------
if (-not $ClientId) {
    if (-not (Test-Path -LiteralPath $RutaCertificado)) {
        New-Item -ItemType Directory -Path $RutaCertificado | Out-Null
    }

    Write-Paso "Registrando la app '$NombreApp' en $Tenant (abre el navegador para iniciar sesión)"
    $registro = Register-PnPEntraIDApp -ApplicationName $NombreApp -Tenant $Tenant -OutPath $RutaCertificado `
        -GraphApplicationPermissions 'Sites.Selected' `
        -SharePointApplicationPermissions 'Sites.Selected' `
        -ValidYears 2

    $valor = Get-ValorResultado $registro @('AzureAppId/ClientId', 'ClientId', 'AppId', 'AzureAppId')
    if (-not $valor) {
        throw 'No se pudo leer el client id del resultado de Register-PnPEntraIDApp. Búscalo en Entra (Registros de aplicaciones) y vuelve a correr con -ClientId.'
    }
    $ClientId = [guid] $valor

    Write-Warning @"
Falta el consentimiento de administrador para Sites.Selected (Graph y SharePoint).
Si el navegador no lo pidió, dalo desde Entra > Registros de aplicaciones > $NombreApp > Permisos de API
> "Conceder consentimiento de administrador", o con esta URL:
https://login.microsoftonline.com/$Tenant/adminconsent?client_id=$ClientId
"@
    Read-Host 'Cuando el consentimiento esté dado, presiona Enter para continuar' | Out-Null
}

Write-Paso "Conectando al sitio ($UrlSitio)"
Connect-PnPOnline -Url $UrlSitio -Interactive -ClientId $ClientIdPnP

Write-Paso "Rol '$Rol' para la app $ClientId solo sobre $UrlSitio"
$existentes = @(Get-PnPEntraIDAppSitePermission -AppIdentity $ClientId.ToString() -ErrorAction SilentlyContinue)
if ($existentes.Count -eq 0) {
    Grant-PnPEntraIDAppSitePermission -AppId $ClientId -DisplayName $NombreApp -Permissions $Permiso -Site $UrlSitio | Out-Null
    Write-Information "  + concedido $Permiso"
}
else {
    foreach ($permiso in $existentes) {
        Set-PnPEntraIDAppSitePermission -PermissionId $permiso.Id -Permissions $Permiso -Site $UrlSitio | Out-Null
        Write-Information "  ~ actualizado a $Permiso (permiso $($permiso.Id))"
    }
}

# ---------------------------------------------------------------------------
Write-Paso 'Datos para user-secrets (pégalos en la carpeta LogisticaBackend)'
$tenantId = Get-PnPTenantId -TenantUrl $UrlTenant

$cer = Get-ChildItem -LiteralPath $RutaCertificado -Filter '*.cer' -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
$pfx = Get-ChildItem -LiteralPath $RutaCertificado -Filter '*.pfx' -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1

Write-Output "dotnet user-secrets set `"SharePoint:TenantId`" `"$tenantId`""
Write-Output "dotnet user-secrets set `"SharePoint:ClientId`" `"$ClientId`""
if ($cer) {
    $certificado = Get-PfxCertificate -FilePath $cer.FullName
    Write-Output "dotnet user-secrets set `"SharePoint:CertificadoHuella`" `"$($certificado.Thumbprint)`""
    Write-Information "  Vence el $($certificado.NotAfter.ToString('yyyy-MM-dd'))"
}
else {
    Write-Warning "No se encontró un .cer en $RutaCertificado para calcular la huella."
}
if ($pfx) {
    Write-Output "dotnet user-secrets set `"SharePoint:CertificadoRuta`" `"$($pfx.FullName)`""
}
