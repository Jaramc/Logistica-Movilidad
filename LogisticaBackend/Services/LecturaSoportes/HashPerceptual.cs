using LogisticaBackend.Configuration;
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

    /// <summary>Ancho de la reducción intermedia antes del promedio por celdas.</summary>
    private const int AnchoIntermedio = 512;

    /// <summary>Lado máximo al que se decodifica la foto: el doble de lo que necesita la reducción intermedia.</summary>
    private const int LadoDecodificado = 1024;

    /// <summary>Diferencia mínima de luma (0–255) para que un pixel cuente como más claro que su vecino.</summary>
    public const double MargenLuma = 2.0;

    /// <summary>Null si no es una imagen que SkiaSharp pueda decodificar (PDF, HEIC sin códec, bytes dañados).</summary>
    public static long? Calcular(byte[] contenido, ImagenesOptions? topes = null)
    {
        // 1. Reducción intermedia: se decodifica ya reducida, nunca la imagen completa (H31).
        using var original = ImagenSegura.Decodificar(contenido, LadoDecodificado, topes);
        if (original is null) return null;
        var escala = Math.Min(1.0, AnchoIntermedio / (double)original.Width);
        var ancho = Math.Max(Ancho, (int)Math.Round(original.Width * escala));
        var alto = Math.Max(Alto, (int)Math.Round(original.Height * escala));
        using var intermedia = original.Resize(new SKImageInfo(ancho, alto, SKColorType.Rgba8888, SKAlphaType.Premul),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        if (intermedia is null) return null;

        // 2. Escala de grises y promedio de área exacto por celda de 9×8: cada celda promedia todos sus
        //    pixeles. Muestrear unos pocos pixeles (reducir directo a 9×8) hacía que una foto
        //    recomprimida o redimensionada cambiara muchos bits.
        var suma = new double[Ancho * Alto];
        var cuenta = new int[Ancho * Alto];
        var pixeles = intermedia.Pixels;
        for (var y = 0; y < alto; y++)
        {
            var celdaY = y * Alto / alto;
            for (var x = 0; x < ancho; x++)
            {
                var celda = celdaY * Ancho + x * Ancho / ancho;
                suma[celda] += Luma(pixeles[y * ancho + x]);
                cuenta[celda]++;
            }
        }

        ulong hash = 0;
        var bit = 0;
        for (var y = 0; y < Alto; y++)
        {
            for (var x = 0; x < Ancho - 1; x++, bit++)
            {
                var izquierda = suma[y * Ancho + x] / cuenta[y * Ancho + x];
                var derecha = suma[y * Ancho + x + 1] / cuenta[y * Ancho + x + 1];
                // Margen: en las zonas planas (el papel) dos celdas casi iguales darían un bit al azar
                // según el ruido de la compresión; con el margen dan 0 en las dos fotos.
                if (izquierda > derecha + MargenLuma) hash |= 1UL << bit;
            }
        }
        return unchecked((long)hash);
    }

    /// <summary>Bits distintos entre dos hashes (distancia de Hamming).</summary>
    public static int Distancia(long a, long b) => BitOperations.PopCount(unchecked((ulong)(a ^ b)));

    public static bool EsImagen(string contentType) => contentType is "image/jpeg" or "image/png" or "image/webp";

    private static double Luma(SKColor c) => 0.299 * c.Red + 0.587 * c.Green + 0.114 * c.Blue;
}
