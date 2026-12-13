using System.Security.Cryptography;
using System.Text.RegularExpressions;
using LogisticaBackend.Configuration;
using Microsoft.Extensions.Options;
using SkiaSharp;

namespace LogisticaBackend.Services;

/// <summary>
/// Convierte la imagen que sube un usuario en su foto de perfil: WebP de 256 × 256, recortada al centro. Siempre se
/// vuelve a codificar a partir de los pixeles, así que no sobreviven los metadatos (EXIF, GPS) ni nada agregado al archivo.
/// </summary>
public static class FotoPerfil
{
    public const long TamanoMaximoBytes = 2 * 1024 * 1024;

    /// <summary>El archivo más los encabezados del formulario.</summary>
    public const long TamanoMaximoCuerpo = TamanoMaximoBytes + 64 * 1024;

    public const int Lado = 256;
    public const string ContentType = "image/webp";
    private const int Calidad = 85;

    /// <summary>Una foto más alargada que esto se amplía un poco al recortar; evita decodificar de más.</summary>
    private const int LadoMaximoDecodificado = 2048;

    /// <summary>JPEG, PNG o WebP por sus primeros bytes. La extensión y el tipo que declare el navegador no cuentan.</summary>
    public static bool EsFormatoAdmitido(ReadOnlySpan<byte> inicio)
    {
        var tipo = DetectorTipoArchivo.Detectar(inicio);
        return tipo == DetectorTipoArchivo.Jpeg || tipo == DetectorTipoArchivo.Png
            || (inicio.Length >= 12 && inicio.StartsWith("RIFF"u8) && inicio.Slice(8, 4).SequenceEqual("WEBP"u8));
    }

    /// <summary>La foto lista para guardar, o null si la imagen no se puede abrir o pasa del tope de megapixeles.</summary>
    public static byte[]? Recodificar(byte[] contenido, ImagenesOptions? topes = null)
    {
        SKEncodedOrigin orientacion;
        int ladoMaximo;
        using (var datos = SKData.CreateCopy(contenido))
        using (var codec = SKCodec.Create(datos))
        {
            if (codec is null || codec.Info.Width < 1 || codec.Info.Height < 1) return null;
            orientacion = codec.EncodedOrigin;
            // Para que el lado menor quede en 256, el mayor crece en la misma proporción.
            var (mayor, menor) = (Math.Max(codec.Info.Width, codec.Info.Height), Math.Min(codec.Info.Width, codec.Info.Height));
            ladoMaximo = (int)Math.Min(LadoMaximoDecodificado, Math.Ceiling(Lado * (double)mayor / menor));
        }

        using var imagen = ImagenSegura.Decodificar(contenido, ladoMaximo, topes);
        if (imagen is null) return null;

        using var superficie = SKSurface.Create(new SKImageInfo(Lado, Lado, SKColorType.Rgba8888, SKAlphaType.Premul));
        var lienzo = superficie.Canvas;
        lienzo.Clear(SKColors.White);
        // La orientación de la cámara venía en el EXIF, que se descarta: se aplica a los pixeles.
        lienzo.Concat(Orientar(orientacion));
        var escala = Lado / (float)Math.Min(imagen.Width, imagen.Height);
        var (ancho, alto) = (imagen.Width * escala, imagen.Height * escala);
        using var original = SKImage.FromBitmap(imagen);
        lienzo.DrawImage(original, SKRect.Create((Lado - ancho) / 2, (Lado - alto) / 2, ancho, alto),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));

        using var resultado = superficie.Snapshot();
        using var codificada = resultado.Encode(SKEncodedImageFormat.Webp, Calidad);
        return codificada?.ToArray();
    }

    /// <summary>Giro o reflejo dentro del cuadrado, según la orientación EXIF.</summary>
    private static SKMatrix Orientar(SKEncodedOrigin o) => o switch
    {
        SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, Lado, 0, 1, 0, 0, 0, 1),
        SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, Lado, 0, -1, Lado, 0, 0, 1),
        SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, Lado, 0, 0, 1),
        SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightTop => new SKMatrix(0, -1, Lado, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, Lado, -1, 0, Lado, 0, 0, 1),
        SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, Lado, 0, 0, 1),
        _ => SKMatrix.Identity,
    };
}

/// <summary>
/// Fotos de perfil en {Almacen}/perfiles/{nombre aleatorio}.webp. Aparte del almacén de soportes, que es de solo
/// inserción: aquí la foto anterior sí se borra al cambiarla o quitarla.
/// </summary>
public sealed partial class AlmacenFotosPerfil(IOptions<AlmacenOptions> opciones, IHostEnvironment entorno)
{
    private readonly string _carpeta = Path.Combine(opciones.Value.RutaEfectiva(entorno), "perfiles");

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex NombreValido();

    /// <summary>Guarda la foto ya recodificada y devuelve su nombre aleatorio.</summary>
    public async Task<string> GuardarAsync(byte[] foto, CancellationToken ct)
    {
        Directory.CreateDirectory(_carpeta);
        var nombre = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        await using var archivo = new FileStream(Ruta(nombre), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await archivo.WriteAsync(foto, ct);
        return nombre;
    }

    /// <summary>Null si el archivo no está (por ejemplo, un backup de la base sin el del almacén).</summary>
    public Stream? Abrir(string nombre)
    {
        var ruta = Ruta(nombre);
        return File.Exists(ruta) ? new FileStream(ruta, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete) : null;
    }

    public void Borrar(string nombre) => File.Delete(Ruta(nombre));

    private string Ruta(string nombre) => NombreValido().IsMatch(nombre)
        ? Path.Combine(_carpeta, nombre + ".webp")
        : throw new ArgumentException("Nombre de foto no válido.", nameof(nombre));
}
