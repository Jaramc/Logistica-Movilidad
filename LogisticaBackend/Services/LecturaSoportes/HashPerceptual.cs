using System.Numerics;
using SkiaSharp;

namespace LogisticaBackend.Services.LecturaSoportes;

/// <summary>
/// Hash perceptual dHash de 64 bits (fase 3, A05): la imagen se reduce a 9×8 en escala de grises y
/// cada bit dice si un pixel es más claro que su vecino de la derecha. Una foto recomprimida o
/// redimensionada da casi el mismo hash; dos documentos distintos no.
/// </summary>
public static class HashPerceptual
{
    private const int Ancho = 9, Alto = 8;

    /// <summary>Null si no es una imagen que SkiaSharp pueda decodificar (PDF, HEIC sin códec, bytes dañados).</summary>
    public static long? Calcular(byte[] contenido)
    {
        // SKBitmap.Decode lanza si no hay códec para los bytes: se pide el códec primero.
        using var datos = SKData.CreateCopy(contenido);
        using var codec = SKCodec.Create(datos);
        if (codec is null) return null;
        using var original = SKBitmap.Decode(codec);
        if (original is null || original.Width < 1 || original.Height < 1) return null;

        // Mipmaps: reducir de miles de pixeles a 9×8 sin que el muestreo salte detalles al azar.
        using var reducida = original.Resize(new SKImageInfo(Ancho, Alto, SKColorType.Rgba8888, SKAlphaType.Premul),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        if (reducida is null) return null;

        ulong hash = 0;
        var bit = 0;
        for (var y = 0; y < Alto; y++)
        {
            for (var x = 0; x < Ancho - 1; x++, bit++)
            {
                if (Luma(reducida.GetPixel(x, y)) > Luma(reducida.GetPixel(x + 1, y))) hash |= 1UL << bit;
            }
        }
        return unchecked((long)hash);
    }

    /// <summary>Bits distintos entre dos hashes (distancia de Hamming).</summary>
    public static int Distancia(long a, long b) => BitOperations.PopCount(unchecked((ulong)(a ^ b)));

    public static bool EsImagen(string contentType) => contentType is "image/jpeg" or "image/png";

    private static double Luma(SKColor c) => 0.299 * c.Red + 0.587 * c.Green + 0.114 * c.Blue;
}
