using System.Text;

namespace LogisticaBackend.Services;

/// <summary>Tipo de archivo reconocido por sus bytes iniciales.</summary>
public record TipoArchivo(string ContentType, string Extension);

/// <summary>
/// Reconoce JPEG, PNG, WebP, HEIC/HEIF y PDF por su firma binaria. La extensión y el Content-Type que
/// declare quien envía el archivo no cuentan.
/// </summary>
public static class DetectorTipoArchivo
{
    public static readonly TipoArchivo Jpeg = new("image/jpeg", "jpg");
    public static readonly TipoArchivo Png = new("image/png", "png");
    public static readonly TipoArchivo Heic = new("image/heic", "heic");
    public static readonly TipoArchivo Webp = new("image/webp", "webp");
    public static readonly TipoArchivo Pdf = new("application/pdf", "pdf");

    private static readonly byte[] FirmaJpeg = { 0xFF, 0xD8, 0xFF };
    private static readonly byte[] FirmaPng = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
    private static readonly byte[] FirmaPdf = "%PDF-"u8.ToArray();

    /// <summary>Marcas ISO-BMFF ("ftyp") de las imágenes HEIC/HEIF que generan los teléfonos.</summary>
    private static readonly HashSet<string> MarcasHeif = new(StringComparer.Ordinal)
    {
        "heic", "heix", "hevc", "hevx", "heim", "heis", "mif1", "msf1",
    };

    /// <summary>Bytes mínimos que conviene pasar para reconocer cualquier tipo.</summary>
    public const int BytesNecesarios = 12;

    public static TipoArchivo? Detectar(ReadOnlySpan<byte> inicio)
    {
        if (inicio.StartsWith(FirmaJpeg)) return Jpeg;
        if (inicio.StartsWith(FirmaPng)) return Png;
        if (inicio.StartsWith(FirmaPdf)) return Pdf;
        // WebP: "RIFF" + tamaño (4 bytes) + "WEBP".
        if (inicio.Length >= 12 && inicio[..4].SequenceEqual("RIFF"u8) && inicio.Slice(8, 4).SequenceEqual("WEBP"u8)) return Webp;
        if (inicio.Length >= 12 && inicio.Slice(4, 4).SequenceEqual("ftyp"u8)
            && MarcasHeif.Contains(Encoding.ASCII.GetString(inicio.Slice(8, 4))))
        {
            return Heic;
        }
        return null;
    }
}
