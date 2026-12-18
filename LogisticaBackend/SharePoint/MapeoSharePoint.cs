using System.Globalization;
using System.Text.Json;
using LogisticaBackend.Domain.Services;
using Microsoft.Kiota.Abstractions.Serialization;

namespace LogisticaBackend.SharePoint;

/// <summary>Nombres internos de los campos (los mismos que crea infra/sharepoint/1-Crear-SitioViajes.ps1).</summary>
public static class CamposSp
{
    public const string Titulo = "Title";

    // Viajes (app)
    public const string PlacaLookupId = "PlacaLookupId";
    public const string Origen = "Origen";
    public const string Destino = "Destino";
    public const string Cliente = "Cliente";
    public const string Manifiesto = "Manifiesto";
    public const string Flete = "Flete";
    public const string AnticipoDeclarado = "AnticipoDeclarado";
    public const string FechaInicio = "FechaInicio";
    public const string FechaFin = "FechaFin";
    public const string EstadoApp = "EstadoApp";

    // Viajes (backend)
    public const string IdSistema = "IdSistema";
    public const string EstadoSistema = "EstadoSistema";
    public const string Semaforo = "Semaforo";
    public const string SaldoEstimado = "SaldoEstimado";
    public const string TrasladosResumen = "TrasladosResumen";
    public const string MensajeSistema = "MensajeSistema";

    // Soportes (app)
    public const string ViajeLookupId = "ViajeLookupId";
    public const string Tipo = "Tipo";
    public const string ValorConductor = "ValorConductor";
    public const string Categoria = "Categoria";
    public const string Nota = "Nota";
    public const string NombreVendedor = "NombreVendedor";
    public const string DocumentoVendedor = "DocumentoVendedor";
    public const string CelularVendedor = "CelularVendedor";
    public const string CapturadoEn = "CapturadoEn";

    /// <summary>
    /// Sí/No, por defecto No. La app lo pone en Sí en un segundo guardado, cuando ya subieron todas
    /// las fotos. La ingesta ignora los soportes con Listo = No.
    /// </summary>
    public const string Listo = "Listo";

    // Soportes (backend)
    public const string ValorLeido = "ValorLeido";
    public const string ProveedorLeido = "ProveedorLeido";
    public const string MotivoRechazo = "MotivoRechazo";

    // Perfiles (backend)
    public const string SaldoActual = "SaldoActual";
    public const string SaldoTexto = "SaldoTexto";
    public const string UltimosMovimientos = "UltimosMovimientos";
    public const string ActualizadoEn = "ActualizadoEn";

    // Reportes
    public const string Valor = "Valor";
    public const string Fecha = "Fecha";
    public const string Respuesta = "Respuesta";

    /// <summary>Valores de EstadoApp en la lista Viajes.</summary>
    public const string EstadoAppAbierto = "Abierto";
    public const string EstadoAppEnviadoARevision = "EnviadoARevision";
}

/// <summary>Viaje tal como lo escribió el conductor en la app.</summary>
public record ViajeSp(
    int Id, Guid? CreadoPor, DateTimeOffset? CreadoEn, int? PlacaId, string? Origen, string? Destino, string? Cliente,
    string? Manifiesto, decimal? Flete, decimal? AnticipoDeclarado, DateOnly? FechaInicio, DateOnly? FechaFin, string? EstadoApp);

public record SoporteSp(
    int Id, Guid? CreadoPor, DateTimeOffset? CreadoEn, int? ViajeId, string? Tipo, decimal? ValorConductor, string? Categoria,
    string? Nota, string? NombreVendedor, string? DocumentoVendedor, string? CelularVendedor, DateTimeOffset? CapturadoEn,
    bool Listo = false);

public record PerfilSp(int Id, Guid? CreadoPor, DateTimeOffset? CreadoEn);

public record ReporteSp(
    int Id, Guid? CreadoPor, DateTimeOffset? CreadoEn, string? Tipo, int? ViajeId, decimal? Valor, DateOnly? Fecha, string? Nota);

/// <summary>
/// Traduce entre los campos de SharePoint y tipos de .NET. Graph devuelve los números como
/// double, las búsquedas como "{Campo}LookupId" en texto y las fechas en UTC: una fecha sin hora
/// guardada en un sitio con zona de Colombia llega como "2026-11-01T05:00:00Z".
/// </summary>
public static class MapeoSharePoint
{
    public static ViajeSp AViaje(ElementoSp e) => new(
        e.Id, e.CreadoPor, e.CreadoEn,
        Entero(e.Campos, CamposSp.PlacaLookupId),
        Texto(e.Campos, CamposSp.Origen), Texto(e.Campos, CamposSp.Destino), Texto(e.Campos, CamposSp.Cliente),
        Texto(e.Campos, CamposSp.Manifiesto),
        Decimal(e.Campos, CamposSp.Flete), Decimal(e.Campos, CamposSp.AnticipoDeclarado),
        Fecha(e.Campos, CamposSp.FechaInicio), Fecha(e.Campos, CamposSp.FechaFin),
        Texto(e.Campos, CamposSp.EstadoApp));

    public static SoporteSp ASoporte(ElementoSp e) => new(
        e.Id, e.CreadoPor, e.CreadoEn,
        Entero(e.Campos, CamposSp.ViajeLookupId),
        Texto(e.Campos, CamposSp.Tipo), Decimal(e.Campos, CamposSp.ValorConductor), Texto(e.Campos, CamposSp.Categoria),
        Texto(e.Campos, CamposSp.Nota), Texto(e.Campos, CamposSp.NombreVendedor), Texto(e.Campos, CamposSp.DocumentoVendedor),
        Texto(e.Campos, CamposSp.CelularVendedor), FechaHora(e.Campos, CamposSp.CapturadoEn),
        SiNo(e.Campos, CamposSp.Listo) ?? false);

    public static PerfilSp APerfil(ElementoSp e) => new(e.Id, e.CreadoPor, e.CreadoEn);

    public static ReporteSp AReporte(ElementoSp e) => new(
        e.Id, e.CreadoPor, e.CreadoEn,
        Texto(e.Campos, CamposSp.Tipo), Entero(e.Campos, CamposSp.ViajeLookupId),
        Decimal(e.Campos, CamposSp.Valor), Fecha(e.Campos, CamposSp.Fecha), Texto(e.Campos, CamposSp.Nota));

    // ---- Lectura de un campo ya normalizado ----

    /// <summary>Texto sin caracteres de control ni espacios en los extremos; null si está vacío.</summary>
    public static string? Texto(IReadOnlyDictionary<string, object?> campos, string nombre) =>
        campos.TryGetValue(nombre, out var v) && v is not null && Convert.ToString(v, CultureInfo.InvariantCulture) is { } s
            && TextoVisible.Recortar(QuitarControles(s)) is { Length: > 0 } t ? t : null; // también los invisibles (H28)

    /// <summary>
    /// Quita los caracteres de control (un NUL, un escape…) salvo la tabulación y los saltos de línea.
    /// PostgreSQL no acepta U+0000 en un texto: antes, un soporte con un NUL fallaba al guardarse (H18, H24).
    /// </summary>
    public static string QuitarControles(string texto) =>
        texto.Any(EsControlNoPermitido) ? string.Concat(texto.Where(c => !EsControlNoPermitido(c))) : texto;

    private static bool EsControlNoPermitido(char c) => char.IsControl(c) && c is not ('\t' or '\n' or '\r');

    public static decimal? Decimal(IReadOnlyDictionary<string, object?> campos, string nombre) =>
        campos.TryGetValue(nombre, out var v) ? v switch
        {
            decimal d => d,
            string s when decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) => d,
            _ => null,
        } : null;

    /// <summary>Campo Sí/No. Graph lo devuelve como booleano; null si falta o no se reconoce.</summary>
    public static bool? SiNo(IReadOnlyDictionary<string, object?> campos, string nombre) =>
        campos.TryGetValue(nombre, out var v) ? v switch
        {
            bool b => b,
            decimal d => d != 0m,
            string s when bool.TryParse(s.Trim(), out var b) => b,
            string s when s.Trim() is "1" => true,
            string s when s.Trim() is "0" => false,
            _ => null,
        } : null;

    public static int? Entero(IReadOnlyDictionary<string, object?> campos, string nombre) =>
        Decimal(campos, nombre) is { } d && d == Math.Truncate(d) && d is >= int.MinValue and <= int.MaxValue ? (int)d : null;

    public static DateTimeOffset? FechaHora(IReadOnlyDictionary<string, object?> campos, string nombre) =>
        campos.TryGetValue(nombre, out var v) && v is string s
            && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var f) ? f : null;

    /// <summary>Fecha del calendario en Colombia (UTC-5).</summary>
    public static DateOnly? Fecha(IReadOnlyDictionary<string, object?> campos, string nombre) =>
        FechaHora(campos, nombre) is { } f ? DateOnly.FromDateTime(f.ToOffset(FechaNegocio.DesfaseColombia).DateTime) : null;

    // ---- Escritura ----

    /// <summary>Fecha y hora como la espera SharePoint (ISO 8601 en UTC).</summary>
    public static string AIso(DateTime utc) =>
        DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    // ---- Normalización de lo que devuelve Graph ----

    public static Dictionary<string, object?> Normalizar(IDictionary<string, object>? datos)
    {
        var campos = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (datos is null) return campos;
        foreach (var (clave, valor) in datos)
        {
            // Metadatos de OData (@odata.etag…) no son campos de la lista.
            if (clave.StartsWith('@') || clave.Contains("@odata.", StringComparison.Ordinal)) continue;
            campos[clave] = Valor(valor);
        }
        return campos;
    }

    /// <summary>Convierte un valor de Kiota/JSON a string, decimal, bool o null (listas y objetos, a texto JSON).</summary>
    public static object? Valor(object? v) => v switch
    {
        null or UntypedNull => null,
        UntypedString s => s.GetValue(),
        UntypedBoolean b => b.GetValue(),
        UntypedInteger i => (decimal)i.GetValue(),
        UntypedLong l => (decimal)l.GetValue(),
        UntypedDouble d => ADecimal(d.GetValue()),
        UntypedFloat f => ADecimal(f.GetValue()),
        UntypedDecimal m => m.GetValue(),
        UntypedArray or UntypedObject => JsonSerializer.Serialize(AObjetoPlano((UntypedNode)v)),
        JsonElement e => DesdeJson(e),
        string or bool or decimal => v,
        int i => (decimal)i,
        long l => (decimal)l,
        double d => ADecimal(d),
        float f => ADecimal(f),
        DateTime dt => AIso(dt.ToUniversalTime()),
        DateTimeOffset dto => AIso(dto.UtcDateTime),
        _ => Convert.ToString(v, CultureInfo.InvariantCulture),
    };

    private static object? AObjetoPlano(UntypedNode nodo) => nodo switch
    {
        UntypedArray a => a.GetValue().Select(AObjetoPlano).ToList(),
        UntypedObject o => o.GetValue().ToDictionary(p => p.Key, p => AObjetoPlano(p.Value)),
        _ => Valor(nodo),
    };

    private static object? DesdeJson(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.String => e.GetString(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number => e.TryGetDecimal(out var d) ? d : ADecimal(e.GetDouble()),
        _ => e.GetRawText(),
    };

    // Los montos de SharePoint son pesos con a lo sumo 2 decimales; el redondeo quita el ruido del double.
    private static decimal? ADecimal(double d) =>
        double.IsFinite(d) && Math.Abs(d) < 7.9e27 ? Math.Round((decimal)d, 6) : null;
}
