using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Caching.Memory;

namespace LogisticaBackend.Services.Movi;

/// <summary>Una empresa (persona jurídica o entidad sin ánimo de lucro) del RUES.</summary>
public sealed record EmpresaRues(
    string? Nit, string? DigitoVerificacion, string RazonSocial, string? Sigla,
    string? OrganizacionJuridica, string? EstadoMatricula, string? CamaraComercio, string? UltimoAnoRenovado);

public interface IConsultaRues
{
    Task<IReadOnlyList<EmpresaRues>> PorNitAsync(string nit, CancellationToken cancellationToken);
    Task<IReadOnlyList<EmpresaRues>> PorRazonSocialAsync(string texto, CancellationToken cancellationToken);
}

/// <summary>El servicio de datos abiertos no respondió.</summary>
public sealed class RuesNoDisponibleException(Exception? interna = null)
    : Exception("El registro de datos abiertos (RUES) no respondió.", interna);

/// <summary>
/// Consulta en vivo del RUES en datos.gov.co (API SODA de Socrata), con caché local en memoria. No se
/// descarga el registro completo y solo se piden personas jurídicas: las personas naturales ni se
/// consultan ni se guardan.
///
/// Conjunto verificado el 18/12/2026:
///   "Personas Naturales, Personas Jurídicas y Entidades Sin Animo de Lucro" (Confecámaras),
///   identificador c82u-588k → https://www.datos.gov.co/resource/c82u-588k.json (~9,5 millones de filas).
///   Columnas usadas (todas de tipo texto): nit, digito_verificacion, razon_social, sigla,
///   codigo_organizacion_juridica ('01' = PERSONA NATURAL), organizacion_juridica, estado_matricula,
///   camara_comercio, ultimo_ano_renovado.
///   No se piden nombres, apellidos ni datos del representante legal.
/// </summary>
public sealed class ConsultaRues : IConsultaRues
{
    public const string NombreCliente = "rues";
    public const string Recurso = "resource/c82u-588k.json";
    private const string Columnas =
        "nit,digito_verificacion,razon_social,sigla,organizacion_juridica,estado_matricula,camara_comercio,ultimo_ano_renovado";
    private const string SoloJuridicas = "codigo_organizacion_juridica != '01'";
    private static readonly TimeSpan Vigencia = TimeSpan.FromHours(24);

    private readonly IHttpClientFactory _clientes;
    private readonly IMemoryCache _cache;

    public ConsultaRues(IHttpClientFactory clientes, IMemoryCache cache)
    {
        _clientes = clientes;
        _cache = cache;
    }

    public Task<IReadOnlyList<EmpresaRues>> PorNitAsync(string nit, CancellationToken cancellationToken)
    {
        var digitos = Nit.SoloDigitos(nit);
        if (digitos.Length is < 6 or > 15) return Task.FromResult<IReadOnlyList<EmpresaRues>>([]);
        return ConsultarAsync($"nit='{digitos}' AND {SoloJuridicas}", "nit:" + digitos, cancellationToken);
    }

    public Task<IReadOnlyList<EmpresaRues>> PorRazonSocialAsync(string texto, CancellationToken cancellationToken)
    {
        var limpio = LimpiarRazonSocial(texto);
        if (limpio.Length < 3) return Task.FromResult<IReadOnlyList<EmpresaRues>>([]);
        return ConsultarAsync($"starts_with(razon_social,'{limpio}') AND {SoloJuridicas}", "rs:" + limpio, cancellationToken);
    }

    /// <summary>Mayúsculas, sin tildes, solo letras, dígitos, espacios y . &amp; -: nada que rompa la consulta SoQL.</summary>
    public static string LimpiarRazonSocial(string texto)
    {
        var sb = new StringBuilder();
        foreach (var original in texto)
        {
            // La Ñ se conserva (el RUES la usa); las demás letras pierden la tilde.
            var m = original is 'ñ' or 'Ñ' ? 'Ñ' : char.ToUpperInvariant(original.ToString().Normalize(NormalizationForm.FormD)[0]);
            if (m is 'Ñ' || (m is >= 'A' and <= 'Z') || char.IsAsciiDigit(m) || m is '.' or '&' or '-') sb.Append(m);
            else if (char.IsWhiteSpace(m) && sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
            if (sb.Length >= 80) break;
        }
        return sb.ToString().Trim();
    }

    private async Task<IReadOnlyList<EmpresaRues>> ConsultarAsync(string donde, string claveCache, CancellationToken cancellationToken)
    {
        if (_cache.TryGetValue("rues:" + claveCache, out IReadOnlyList<EmpresaRues>? guardado) && guardado is not null) return guardado;

        var url = $"{Recurso}?$select={Columnas}&$where={Uri.EscapeDataString(donde)}&$limit=5";
        List<FilaRues>? filas;
        try
        {
            filas = await _clientes.CreateClient(NombreCliente).GetFromJsonAsync<List<FilaRues>>(url, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException
                                   && !cancellationToken.IsCancellationRequested)
        {
            throw new RuesNoDisponibleException(ex);
        }

        IReadOnlyList<EmpresaRues> empresas = (filas ?? [])
            // Segunda barrera: aunque el filtro falle, una persona natural nunca se devuelve ni se guarda.
            .Where(f => !string.IsNullOrWhiteSpace(f.RazonSocial) &&
                        !(f.OrganizacionJuridica ?? "").Contains("PERSONA NATURAL", StringComparison.OrdinalIgnoreCase))
            .Select(f => new EmpresaRues(f.Nit, f.DigitoVerificacion, f.RazonSocial!.Trim(), f.Sigla, f.OrganizacionJuridica,
                f.EstadoMatricula, f.CamaraComercio, f.UltimoAnoRenovado))
            .ToList();
        _cache.Set("rues:" + claveCache, empresas, Vigencia);
        return empresas;
    }

    private sealed class FilaRues
    {
        [JsonPropertyName("nit")] public string? Nit { get; set; }
        [JsonPropertyName("digito_verificacion")] public string? DigitoVerificacion { get; set; }
        [JsonPropertyName("razon_social")] public string? RazonSocial { get; set; }
        [JsonPropertyName("sigla")] public string? Sigla { get; set; }
        [JsonPropertyName("organizacion_juridica")] public string? OrganizacionJuridica { get; set; }
        [JsonPropertyName("estado_matricula")] public string? EstadoMatricula { get; set; }
        [JsonPropertyName("camara_comercio")] public string? CamaraComercio { get; set; }
        [JsonPropertyName("ultimo_ano_renovado")] public string? UltimoAnoRenovado { get; set; }
    }
}

/// <summary>NIT colombiano: dígito de verificación de la DIAN (módulo 11).</summary>
public static class Nit
{
    private static readonly int[] Pesos = [3, 7, 13, 17, 19, 23, 29, 37, 41, 43, 47, 53, 59, 67, 71];

    public static string SoloDigitos(string? texto) => new((texto ?? "").Where(char.IsAsciiDigit).ToArray());

    /// <summary>Dígito de verificación de un NIT de hasta 15 dígitos, o null si no es un número válido.</summary>
    public static int? DigitoVerificacion(string nit)
    {
        var d = SoloDigitos(nit);
        if (d.Length is 0 or > 15) return null;
        var suma = 0;
        for (var i = 0; i < d.Length; i++) suma += (d[d.Length - 1 - i] - '0') * Pesos[i];
        var r = suma % 11;
        return r < 2 ? r : 11 - r;
    }

    /// <summary>Separa "900123456-7" en número y dígito. Sin guion, todo es el número.</summary>
    public static (string Numero, int? Digito) Separar(string texto)
    {
        var partes = texto.Split('-', 2, StringSplitOptions.TrimEntries);
        var numero = SoloDigitos(partes[0]);
        int? digito = partes.Length == 2 && SoloDigitos(partes[1]) is { Length: 1 } dv ? dv[0] - '0' : null;
        return (numero, digito);
    }
}
