using LogisticaBackend.Configuration;
using SkiaSharp;

namespace LogisticaBackend.Services;

/// <summary>
/// Única puerta para abrir imágenes que llegan de fuera (H31). Primero lee solo el encabezado y descarta las que
/// pasan del tope de megapixeles; luego decodifica ya reducida, sin tener nunca en memoria la imagen completa de
/// una foto grande: un archivo de pocos KB puede declarar cientos de millones de pixeles.
/// </summary>
public static class ImagenSegura
{
    /// <summary>Pixeles que se decodifican de una vez (unos 64 MB) cuando el formato no sabe reducir (PNG).</summary>
    private const int PixelesPorFranja = 16_000_000;

    private static readonly ImagenesOptions PorDefecto = new();

    private static readonly SKSamplingOptions Muestreo = new(SKFilterMode.Linear, SKMipmapMode.Linear);

    /// <summary>true si el encabezado declara más megapixeles que el tope. false si no es una imagen que se sepa abrir.</summary>
    public static bool PasaDelTope(byte[] contenido, ImagenesOptions? topes = null)
    {
        using var datos = SKData.CreateCopy(contenido);
        using var codec = SKCodec.Create(datos);
        return codec is not null && PasaDelTope(codec, contenido, topes);
    }

    private static bool PasaDelTope(SKCodec codec, byte[] contenido, ImagenesOptions? topes)
    {
        topes ??= PorDefecto;
        var maximo = codec.EncodedFormat == SKEncodedImageFormat.Jpeg && JpegPorFilas(contenido) ? topes.MaxMegapixeles : topes.MaxMegapixelesSinEscalado;
        return (long)codec.Info.Width * codec.Info.Height > maximo * 1_000_000L;
    }

    /// <summary>
    /// true si el JPEG se puede decodificar por filas: secuencial y con todos los componentes en el primer recorrido.
    /// Los demás (los progresivos, sobre todo) obligan a libjpeg a guardar los coeficientes de toda la imagen, aunque se
    /// pida reducida. Ante cualquier duda, false: se aplica el tope menor.
    /// </summary>
    private static bool JpegPorFilas(ReadOnlySpan<byte> jpeg)
    {
        var componentes = 0;
        for (var i = 2; i + 4 <= jpeg.Length;)
        {
            if (jpeg[i] != 0xFF) return false;
            var marca = jpeg[i + 1];
            if (marca == 0xFF) { i++; continue; } // relleno
            var largo = (jpeg[i + 2] << 8) | jpeg[i + 3];
            if (largo < 2 || i + 2 + largo > jpeg.Length) return false;
            var datos = jpeg.Slice(i + 4, largo - 2);
            switch (marca)
            {
                case 0xC0 or 0xC1: // SOF0 y SOF1: secuencial
                    if (datos.Length < 6) return false;
                    componentes = datos[5];
                    break;
                case 0xC4 or 0xC8 or 0xCC: // tablas
                    break;
                case >= 0xC2 and <= 0xCF: // progresivo, sin pérdida o aritmético
                    return false;
                case 0xDA: // primer recorrido
                    return datos.Length > 0 && componentes > 0 && datos[0] == componentes;
            }
            i += 2 + largo;
        }
        return false;
    }

    /// <summary>
    /// La imagen con el lado mayor de <paramref name="ladoMaximo"/> pixeles como mucho (nunca la amplía). Null si no se
    /// puede decodificar o si pasa del tope.
    /// </summary>
    public static SKBitmap? Decodificar(byte[] contenido, int ladoMaximo, ImagenesOptions? topes = null)
    {
        using var datos = SKData.CreateCopy(contenido);
        using var codec = SKCodec.Create(datos);
        if (codec is null || codec.Info.Width < 1 || codec.Info.Height < 1 || PasaDelTope(codec, contenido, topes)) return null;

        var escala = Math.Min(1.0, ladoMaximo / (double)Math.Max(codec.Info.Width, codec.Info.Height));
        var destino = new SKImageInfo(Math.Max(1, (int)Math.Round(codec.Info.Width * escala)), Math.Max(1, (int)Math.Round(codec.Info.Height * escala)),
            SKColorType.Rgba8888, SKAlphaType.Premul);

        // El JPEG se reduce al decodificar (octavos): se toma la menor reducción que no quede por debajo del destino.
        var tamano = codec.Info.Size;
        for (var octavos = 1; octavos < 8; octavos++)
        {
            var reducido = codec.GetScaledDimensions(octavos / 8f);
            if (reducido.Width < destino.Width || reducido.Height < destino.Height) continue;
            tamano = reducido;
            break;
        }

        var porFranjas = (long)tamano.Width * tamano.Height > PixelesPorFranja && tamano == codec.Info.Size;
        if (porFranjas) return DecodificarPorFranjas(codec, destino);

        var bitmap = new SKBitmap(new SKImageInfo(tamano.Width, tamano.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        bitmap.Erase(SKColors.White); // si la foto viene cortada, lo que falta queda en blanco
        if (!Sirve(codec.GetPixels(bitmap.Info, bitmap.GetPixels())))
        {
            bitmap.Dispose();
            return null;
        }
        if (bitmap.Width == destino.Width && bitmap.Height == destino.Height) return bitmap;
        using (bitmap) return bitmap.Resize(destino, Muestreo);
    }

    /// <summary>Decodifica franjas horizontales y reduce cada una antes de abrir la siguiente.</summary>
    private static SKBitmap? DecodificarPorFranjas(SKCodec codec, SKImageInfo destino)
    {
        var (ancho, alto) = (codec.Info.Width, codec.Info.Height);
        var franjas = Math.Min(destino.Height, (int)Math.Ceiling((double)ancho * alto / PixelesPorFranja));
        var resultado = new SKBitmap(destino);
        for (var i = 0; i < franjas; i++)
        {
            // Cortes en filas del destino, para que las franjas encajen sin costuras.
            var (filaDestino, finDestino) = ((int)((long)destino.Height * i / franjas), (int)((long)destino.Height * (i + 1) / franjas));
            var (fila, fin) = ((int)((long)alto * filaDestino / destino.Height), (int)((long)alto * finDestino / destino.Height));
            using var franja = new SKBitmap(new SKImageInfo(ancho, fin - fila, SKColorType.Rgba8888, SKAlphaType.Premul));
            franja.Erase(SKColors.White);
            var opciones = new SKCodecOptions(new SKRectI(0, fila, ancho, fin));
            // La decodificación por partes se pide con el tamaño completo y el rectángulo: solo se guardan esas filas.
            var inicio = codec.StartIncrementalDecode(new SKImageInfo(ancho, alto, SKColorType.Rgba8888, SKAlphaType.Premul),
                franja.GetPixels(), franja.RowBytes, opciones);
            if (inicio != SKCodecResult.Success || !Sirve(codec.IncrementalDecode(out _)))
            {
                resultado.Dispose();
                return null;
            }
            using var reducida = franja.Resize(new SKImageInfo(destino.Width, finDestino - filaDestino, SKColorType.Rgba8888, SKAlphaType.Premul), Muestreo);
            if (reducida is null)
            {
                resultado.Dispose();
                return null;
            }
            reducida.GetPixelSpan().CopyTo(resultado.GetPixelSpan()[(filaDestino * resultado.RowBytes)..]);
        }
        return resultado;
    }

    /// <summary>Una foto cortada al final se usa con lo que trae, como antes.</summary>
    private static bool Sirve(SKCodecResult r) => r is SKCodecResult.Success or SKCodecResult.IncompleteInput or SKCodecResult.ErrorInInput;
}
