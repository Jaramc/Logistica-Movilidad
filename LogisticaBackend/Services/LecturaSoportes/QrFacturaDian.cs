using System.Globalization;
using System.Text.RegularExpressions;
using LogisticaBackend.Domain.Services;

namespace LogisticaBackend.Services.LecturaSoportes;

/// <summary>Lo que se pudo sacar del QR de una factura electrónica.</summary>
/// <param name="DvValido">false si el QR trae un DV escrito y no coincide con el calculado.</param>
/// <param name="NitComprador">DocAdq: NIT o documento del adquiriente, sin DV.</param>
public record DatosQrDian(string? NumeroFactura, DateOnly? Fecha, string? NitEmisor, int? DvEmisor, decimal? ValorTotal, string? Cufe, bool DvValido = true,
    string? NitComprador = null)
{
    /// <summary>Con NIT, valor y CUFE no hace falta Azure.</summary>
    public bool Completo => NitEmisor is not null && ValorTotal is not null && Cufe is not null && DvValido;
}

/// <summary>
/// Interpreta los dos formatos del QR de la factura electrónica de la DIAN:
/// 1. Texto con claves (NumFac, FecFac, NitFac, DocAdq, ValFac, ValIva, ValOtroIm, ValTolFac, CUFE…),
///    separadas por saltos de línea o espacios, con ":" o "=".
/// 2. Solo la URL de consulta con documentkey={CUFE} (sin NIT ni valor: los completa Azure).
/// </summary>
public static partial class QrFacturaDian
{
    [GeneratedRegex(@"(?<clave>NumFac|FecFac|NitFac|DocAdq|ValTolFac|ValTotFac|CUFE|CUDE)\s*[:=]\s*(?<valor>[^\s]+)", RegexOptions.IgnoreCase)]
    private static partial Regex Clave();

    [GeneratedRegex(@"documentkey=(?<cufe>[0-9a-fA-F]{40,128})", RegexOptions.IgnoreCase)]
    private static partial Regex UrlConsulta();

    [GeneratedRegex("^[0-9a-fA-F]{40,128}$")]
    private static partial Regex Hex();

    /// <summary>Null si el texto no es un QR de factura electrónica.</summary>
    public static DatosQrDian? Interpretar(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto)) return null;

        var claves = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Clave().Matches(texto))
        {
            claves.TryAdd(m.Groups["clave"].Value, m.Groups["valor"].Value.Trim().TrimEnd(';', ','));
        }

        var cufe = Primero(claves, "CUFE", "CUDE") is { } c && Hex().IsMatch(c) ? c.ToLowerInvariant() : null;
        cufe ??= UrlConsulta().Match(texto) is { Success: true } url ? url.Groups["cufe"].Value.ToLowerInvariant() : null;

        string? nit = null;
        int? dv = null;
        var dvValido = true;
        if (Primero(claves, "NitFac") is { } nitTexto && NitDian.Separar(nitTexto) is { } separado)
        {
            nit = separado.Nit;
            var calculado = NitDian.CalcularDv(nit);
            if (separado.DvEscrito is { } escrito && escrito != calculado) dvValido = false;
            dv = separado.DvEscrito ?? calculado;
        }

        var valor = Monto(Primero(claves, "ValTolFac", "ValTotFac"));
        var fecha = Primero(claves, "FecFac") is { } f
            ? (DateOnly.TryParseExact(f, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : FechaParser.Parse(f))
            : null;
        var numero = Primero(claves, "NumFac");

        if (cufe is null && nit is null && valor is null) return null;
        var comprador = NitDian.Separar(Primero(claves, "DocAdq"))?.Nit;
        return new DatosQrDian(numero, fecha, nit, dv, valor, cufe, dvValido, comprador);
    }

    private static string? Primero(Dictionary<string, string> claves, params string[] nombres) =>
        nombres.Select(n => claves.GetValueOrDefault(n)).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

    /// <summary>La DIAN usa punto decimal ("1785000.00"); si no, se intenta el formato colombiano.</summary>
    private static decimal? Monto(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto)) return null;
        if (decimal.TryParse(texto, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v) && v >= 0) return v;
        var cop = MontoParser.ParseCop(texto);
        return cop > 0 ? cop : null;
    }
}
