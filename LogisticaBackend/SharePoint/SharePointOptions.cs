using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace LogisticaBackend.SharePoint;

/// <summary>
/// Conexión con el sitio Viajes. Sección "SharePoint". Los valores reales van en user-secrets
/// (los imprimen los scripts de infra/sharepoint). Con <see cref="Habilitado"/> = false (por
/// defecto) se usa el falso en memoria y no se contacta a Microsoft.
/// </summary>
public class SharePointOptions
{
    public const string SectionName = "SharePoint";

    public bool Habilitado { get; set; }

    public string? TenantId { get; set; }
    public string? ClientId { get; set; }

    /// <summary>Ruta del .pfx (fuera del repo). Alternativa: <see cref="CertificadoHuella"/>.</summary>
    public string? CertificadoRuta { get; set; }

    /// <summary>Contraseña del .pfx, si tiene.</summary>
    public string? CertificadoClave { get; set; }

    /// <summary>
    /// Huella del certificado instalado en el almacén "My" del usuario o de la máquina. Si también
    /// hay <see cref="CertificadoRuta"/>, se usa el .pfx y la huella debe coincidir con la suya.
    /// </summary>
    public string? CertificadoHuella { get; set; }

    /// <summary>Id del sitio en el formato de Graph: {host},{id de la colección},{id del web}.</summary>
    public string? SitioId { get; set; }

    /// <summary>URL del sitio, por ejemplo https://contoso.sharepoint.com/sites/Viajes.</summary>
    public string? SitioUrl { get; set; }

    public ListasSharePoint Listas { get; set; } = new();

    public ResilienciaSharePointOptions Resiliencia { get; set; } = new();

    public SincronizacionSharePointOptions Sincronizacion { get; set; } = new();

    /// <summary>Id (GUID) de la lista en SharePoint; es el mismo en Graph y en la REST.</summary>
    public string IdLista(ListaSitio lista) => lista switch
    {
        ListaSitio.Placas => Listas.Placas,
        ListaSitio.Viajes => Listas.Viajes,
        ListaSitio.Soportes => Listas.Soportes,
        ListaSitio.Perfiles => Listas.Perfiles,
        ListaSitio.Reportes => Listas.Reportes,
        _ => throw new ArgumentOutOfRangeException(nameof(lista)),
    } ?? throw new InvalidOperationException($"Falta SharePoint:Listas:{lista}.");
}

public class ListasSharePoint
{
    public string? Placas { get; set; }
    public string? Viajes { get; set; }
    public string? Soportes { get; set; }
    public string? Perfiles { get; set; }
    public string? Reportes { get; set; }
}

public class ResilienciaSharePointOptions
{
    /// <summary>Reintentos después del primer intento.</summary>
    public int MaxReintentos { get; set; } = 5;

    /// <summary>Espera del primer reintento; crece de forma exponencial (con variación aleatoria).</summary>
    public TimeSpan EsperaBase { get; set; } = TimeSpan.FromSeconds(2);

    public TimeSpan TiempoLimiteIntento { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Tope de toda la operación, reintentos incluidos.</summary>
    public TimeSpan TiempoLimiteTotal { get; set; } = TimeSpan.FromMinutes(3);
}

public class SincronizacionSharePointOptions
{
    /// <summary>Si es false no se inicia el worker (las pruebas ejecutan el ciclo a mano).</summary>
    public bool Activa { get; set; } = true;

    /// <summary>Cada cuánto corre el ciclo de ingesta y publicación.</summary>
    public TimeSpan Intervalo { get; set; } = TimeSpan.FromSeconds(60);
}

/// <summary>Valida la sección solo cuando la integración está habilitada.</summary>
public sealed partial class ValidadorSharePointOptions : IValidateOptions<SharePointOptions>
{
    [GeneratedRegex("^[^,\\s]+,[0-9a-fA-F-]{36},[0-9a-fA-F-]{36}$")]
    private static partial Regex FormatoSitioId();

    [GeneratedRegex("^[0-9a-fA-F]{40}$")]
    private static partial Regex FormatoHuella();

    public ValidateOptionsResult Validate(string? name, SharePointOptions o)
    {
        var errores = new List<string>();

        var r = o.Resiliencia;
        if (r.MaxReintentos < 0 || r.EsperaBase <= TimeSpan.Zero || r.TiempoLimiteIntento <= TimeSpan.Zero || r.TiempoLimiteTotal < r.TiempoLimiteIntento)
        {
            errores.Add("SharePoint:Resiliencia tiene valores inválidos.");
        }
        if (o.Sincronizacion.Intervalo < TimeSpan.FromSeconds(10))
        {
            errores.Add("SharePoint:Sincronizacion:Intervalo debe ser de al menos 10 segundos.");
        }

        if (!o.Habilitado)
        {
            return errores.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errores);
        }

        if (!Guid.TryParse(o.TenantId, out _)) errores.Add("SharePoint:TenantId debe ser un GUID.");
        if (!Guid.TryParse(o.ClientId, out _)) errores.Add("SharePoint:ClientId debe ser un GUID.");

        // El script 2 imprime las dos: con ruta, el .pfx manda y la huella sirve para comprobar que es el correcto.
        var conRuta = !string.IsNullOrWhiteSpace(o.CertificadoRuta);
        var conHuella = !string.IsNullOrWhiteSpace(o.CertificadoHuella);
        if (!conRuta && !conHuella)
        {
            errores.Add("SharePoint: defina CertificadoRuta o CertificadoHuella.");
        }
        if (conRuta && !File.Exists(o.CertificadoRuta))
        {
            errores.Add("SharePoint:CertificadoRuta no existe.");
        }
        if (conHuella && !FormatoHuella().IsMatch(o.CertificadoHuella!))
        {
            errores.Add("SharePoint:CertificadoHuella debe tener 40 caracteres hexadecimales.");
        }

        if (string.IsNullOrWhiteSpace(o.SitioId) || !FormatoSitioId().IsMatch(o.SitioId))
        {
            errores.Add("SharePoint:SitioId debe tener el formato {host},{id de la colección},{id del web}.");
        }

        if (!Uri.TryCreate(o.SitioUrl, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
        {
            errores.Add("SharePoint:SitioUrl debe ser una URL https absoluta.");
        }

        foreach (var lista in Enum.GetValues<ListaSitio>())
        {
            var id = lista switch
            {
                ListaSitio.Placas => o.Listas.Placas,
                ListaSitio.Viajes => o.Listas.Viajes,
                ListaSitio.Soportes => o.Listas.Soportes,
                ListaSitio.Perfiles => o.Listas.Perfiles,
                _ => o.Listas.Reportes,
            };
            if (!Guid.TryParse(id, out _)) errores.Add($"SharePoint:Listas:{lista} debe ser un GUID.");
        }

        return errores.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errores);
    }
}
