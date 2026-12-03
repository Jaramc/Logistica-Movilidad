using LogisticaBackend.Configuration;
using SkiaSharp;
using ZXing;
using ZXing.Common;

namespace LogisticaBackend.Services.LecturaSoportes;

/// <summary>
/// Busca un código QR en una foto JPEG o PNG con ZXing.Net (binding de SkiaSharp). HEIC y PDF no
/// se decodifican aquí: pasan directo a Azure, que sí los lee.
/// </summary>
public static class DecodificadorQr
{
    /// <summary>Lados máximos en que se busca, en orden. Nunca se abre la foto a más resolución que la última (H31).</summary>
    private static readonly int[] Lados = [2000, 4000];

    public static bool PuedeLeer(string contentType) => contentType is "image/jpeg" or "image/png";

    /// <summary>Texto del primer QR encontrado, o null (también si la imagen pasa del tope de megapixeles).</summary>
    public static string? Leer(byte[] imagen, ImagenesOptions? topes = null)
    {
        foreach (var lado in Lados)
        {
            using var bitmap = ImagenSegura.Decodificar(imagen, lado, topes);
            if (bitmap is null) return null;
            if (Decodificar(bitmap) is { } texto) return texto;
            if (Math.Max(bitmap.Width, bitmap.Height) < lado) return null; // ya era la imagen completa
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
