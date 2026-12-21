using System.Text.Json;
using LogisticaBackend.Domain.Entities;

namespace LogisticaBackend.Services.CargaOficina;

/// <summary>Auxiliares de los soportes que carga la oficina.</summary>
public static class CargaSoportes
{
    /// <summary>Archivos por soporte, por ejemplo el frente y el respaldo de una factura.</summary>
    public const int MaximoArchivos = 4;

    /// <summary>
    /// Tope de todo el envío de un soporte. Caddy corta en 20 MB (infra/produccion/Caddyfile): cada archivo puede
    /// llegar a 15 MB (el tope del almacén) y entre todos no pueden pasar de esto.
    /// </summary>
    public const long TamanoMaximoEnvio = 19 * 1024 * 1024;

    /// <summary>Tipos que acepta la oficina: fotos (también las de WhatsApp) y PDF de lo escaneado.</summary>
    public static readonly IReadOnlySet<string> TiposPermitidos = new HashSet<string>
    {
        "image/jpeg", "image/png", "image/webp", "application/pdf",
    };

    public const string MotivoBorrado = "Borrado por la oficina antes de leerse.";

    public const string MensajeTipoNoPermitido = "Solo se aceptan fotos JPG, PNG o WebP y documentos PDF de hasta 15 MB.";

    public static string? Texto(string? texto, int maximo) =>
        string.IsNullOrWhiteSpace(texto) ? null : texto.Trim() is var t && t.Length > maximo ? t[..maximo] : texto.Trim();

    /// <summary>Lo que escribió la oficina, para la auditoría (antes y después de corregir).</summary>
    public static object Datos(Soporte s) => new
    {
        tipo = s.Tipo.ToString(), categoria = s.CategoriaConductor, valorDeclarado = s.ValorConductor, fechaAproximada = s.FechaAproximada,
        canal = s.CanalRecepcion?.ToString(), nota = s.NotaCarga, nombreVendedor = s.NombreVendedor, documentoVendedor = s.DocumentoVendedor,
        celularVendedor = s.CelularVendedor,
    };

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    /// <summary>
    /// Copia de lo que llegó la primera vez, con el mismo formato que la de la app (campos y SHA-256 de los
    /// adjuntos): la bandeja la usa para saber qué archivos son originales. Nunca se reemplaza.
    /// </summary>
    public static string Snapshot(Soporte s, IEnumerable<(string Nombre, string Sha256)> adjuntos) =>
        JsonSerializer.Serialize(new
        {
            origen = s.Origen.ToString(),
            campos = new SortedDictionary<string, object?>(StringComparer.Ordinal)
            {
                ["CanalRecepcion"] = s.CanalRecepcion?.ToString(),
                ["Categoria"] = s.CategoriaConductor,
                ["CelularVendedor"] = s.CelularVendedor,
                ["DocumentoVendedor"] = s.DocumentoVendedor,
                ["FechaAproximada"] = s.FechaAproximada?.ToString("yyyy-MM-dd"),
                ["NombreVendedor"] = s.NombreVendedor,
                ["NotaCarga"] = s.NotaCarga,
                ["Tipo"] = s.Tipo.ToString(),
                ["ValorConductor"] = s.ValorConductor,
            },
            adjuntos = adjuntos.OrderBy(a => a.Nombre, StringComparer.Ordinal).ThenBy(a => a.Sha256, StringComparer.Ordinal)
                .Select(a => new { nombre = a.Nombre, sha256 = a.Sha256 }),
        }, Json);
}
