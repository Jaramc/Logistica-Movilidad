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
    /// <summary>Las fotos de teléfono se reducen a este lado máximo si el primer intento no encuentra nada.</summary>
    private const int LadoReducido = 1600;

    public static bool PuedeLeer(string contentType) => contentType is "image/jpeg" or "image/png";

    /// <summary>Texto del primer QR encontrado, o null.</summary>
    public static string? Leer(byte[] imagen)
    {
        // SKBitmap.Decode lanza si no hay códec; se pregunta antes para devolver null con bytes que no son imagen.
        using var datos = new SKMemoryStream(imagen);
        using var codec = SKCodec.Create(datos);
        if (codec is null) return null;
        using var bitmap = SKBitmap.Decode(codec);
        if (bitmap is null) return null;

        var texto = Decodificar(bitmap);
        if (texto is not null) return texto;

        // Un QR pequeño en una foto grande a veces se encuentra mejor con la imagen reducida.
        var lado = Math.Max(bitmap.Width, bitmap.Height);
        if (lado <= LadoReducido) return null;
        var escala = (float)LadoReducido / lado;
        using var reducida = bitmap.Resize(new SKImageInfo((int)(bitmap.Width * escala), (int)(bitmap.Height * escala)), new SKSamplingOptions(SKFilterMode.Linear));
        return reducida is null ? null : Decodificar(reducida);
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
