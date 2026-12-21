using LogisticaBackend.Configuration;
using SkiaSharp;
using ZXing;
using ZXing.Common;

namespace LogisticaBackend.Services.LecturaSoportes;

/// <summary>
/// Busca un código QR en una foto JPEG, PNG o WebP con ZXing.Net (binding de SkiaSharp), o en las primeras
/// páginas de un PDF escaneado (<see cref="RasterizadorPdf"/>). HEIC no se decodifica aquí: pasa directo a
/// Azure, que sí lo lee.
/// </summary>
public static class DecodificadorQr
{
    /// <summary>Lados máximos en que se busca, en orden. Nunca se abre la foto a más resolución que la última (H31).</summary>
    private static readonly int[] Lados = [2000, 4000];

    public static bool PuedeLeer(string contentType) => contentType is "image/jpeg" or "image/png" or "image/webp" or "application/pdf";

    /// <summary>
    /// Texto del primer QR encontrado, o null (también si la imagen pasa del tope de megapixeles). Un PDF se
    /// reconoce por su firma, no por lo que diga quien lo envió.
    /// </summary>
    public static string? Leer(byte[] imagen, ImagenesOptions? topes = null)
    {
        if (imagen.AsSpan().StartsWith("%PDF-"u8)) return LeerPdf(imagen);
        foreach (var lado in Lados)
        {
            using var bitmap = ImagenSegura.Decodificar(imagen, lado, topes);
            if (bitmap is null) return null;
            if (Decodificar(bitmap) is { } texto) return texto;
            if (Math.Max(bitmap.Width, bitmap.Height) < lado) return null; // ya era la imagen completa
        }
        return null;
    }

    private static string? LeerPdf(byte[] pdf)
    {
        foreach (var lado in Lados)
        {
            var paginas = RasterizadorPdf.Paginas(pdf, lado);
            if (paginas is null) return null; // no se pudo abrir: Azure lo lee igual
            foreach (var pagina in paginas)
            {
                using (pagina)
                {
                    if (Decodificar(pagina) is { } texto) return texto;
                }
            }
        }
        return null;
    }

    private static string? Decodificar(SKBitmap bitmap)
    {
        var lector = new ZXing.SkiaSharp.BarcodeReader
        {
            AutoRotate = true,
            Options = new DecodingOptions
            {
                PossibleFormats = [BarcodeFormat.QR_CODE],
                TryHarder = true,
                TryInverted = true,
            },
        };
        return lector.Decode(bitmap)?.Text;
    }
}
