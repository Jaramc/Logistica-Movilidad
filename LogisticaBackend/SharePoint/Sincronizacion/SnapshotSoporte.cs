using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static LogisticaBackend.SharePoint.MapeoSharePoint;

namespace LogisticaBackend.SharePoint.Sincronizacion;

/// <summary>Adjunto tal como se recibió: nombre en SharePoint y SHA-256 del contenido.</summary>
public record AdjuntoRecibido(string Nombre, string Sha256);

/// <summary>
/// Copia de un soporte en el momento en que llega: solo los campos que escribe la app (nunca los
/// del backend) y los SHA-256 de sus adjuntos. Se guarda en Soporte.SnapshotOriginal y no se
/// reemplaza nunca.
/// </summary>
public static class SnapshotSoporte
{
    /// <summary>Campos de la lista Soportes que escribe la app del conductor.</summary>
    public static readonly IReadOnlyList<string> CamposApp =
    [
        CamposSp.ViajeLookupId, CamposSp.Tipo, CamposSp.ValorConductor, CamposSp.Categoria, CamposSp.Nota,
        CamposSp.NombreVendedor, CamposSp.DocumentoVendedor, CamposSp.CelularVendedor, CamposSp.CapturadoEn, CamposSp.Listo,
    ];

    private static readonly JsonSerializerOptions Opciones = new() { WriteIndented = false };

    /// <summary>Solo los campos de la app, normalizados (texto recortado y vacío = null), en orden fijo.</summary>
    public static SortedDictionary<string, object?> CamposDeApp(IReadOnlyDictionary<string, object?> campos)
    {
        var resultado = new SortedDictionary<string, object?>(StringComparer.Ordinal);
        foreach (var nombre in CamposApp)
        {
            campos.TryGetValue(nombre, out var valor);
            resultado[nombre] = valor switch
            {
                string s => QuitarControles(s) is var t && string.IsNullOrWhiteSpace(t) ? null : t.Trim(),
                // Misma escala siempre: 18700, 18700.0 y 18700.00 no deben contar como una edición.
                decimal d => d / 1.0000000000000000000000000000m,
                _ => valor,
            };
        }
        return resultado;
    }

    public static string Crear(IReadOnlyDictionary<string, object?> campos, IEnumerable<AdjuntoRecibido> adjuntos) =>
        JsonSerializer.Serialize(new
        {
            campos = CamposDeApp(campos),
            adjuntos = adjuntos.OrderBy(a => a.Nombre, StringComparer.Ordinal).ThenBy(a => a.Sha256, StringComparer.Ordinal)
                .Select(a => new { nombre = a.Nombre, sha256 = a.Sha256 }),
        }, Opciones);

    /// <summary>
    /// Huella barata (sin descargar adjuntos): campos de la app y nombres de los adjuntos. Sirve
    /// para reconocer que un cambio del delta fue una escritura propia del backend.
    /// </summary>
    public static string Huella(IReadOnlyDictionary<string, object?> campos, IEnumerable<string> nombresAdjuntos)
    {
        var texto = JsonSerializer.Serialize(new
        {
            campos = CamposDeApp(campos),
            adjuntos = nombresAdjuntos.Order(StringComparer.Ordinal),
        }, Opciones);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(texto)));
    }

    /// <summary>
    /// Nombres de los campos de la app cuyo valor actual difiere del snapshot. Un campo que el
    /// snapshot no tiene (snapshot anterior a que existiera el campo, como Listo) no se compara.
    /// </summary>
    public static IReadOnlyList<string> CamposCambiados(string snapshot, IReadOnlyDictionary<string, object?> camposActuales)
    {
        using var doc = JsonDocument.Parse(snapshot);
        var originales = doc.RootElement.GetProperty("campos");
        var actuales = CamposDeApp(camposActuales);
        var cambiados = new List<string>();
        foreach (var (nombre, valor) in actuales)
        {
            if (!originales.TryGetProperty(nombre, out var original)) continue;
            if (original.GetRawText() != JsonSerializer.Serialize(valor, Opciones)) cambiados.Add(nombre);
        }
        return cambiados;
    }

    /// <summary>SHA-256 de los adjuntos del snapshot.</summary>
    public static IReadOnlySet<string> HashesOriginales(string snapshot)
    {
        using var doc = JsonDocument.Parse(snapshot);
        return doc.RootElement.GetProperty("adjuntos").EnumerateArray()
            .Select(a => a.GetProperty("sha256").GetString()!)
            .ToHashSet(StringComparer.Ordinal);
    }
}
