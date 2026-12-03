using LogisticaBackend.Services.LecturaSoportes;
using Shouldly;
using SkiaSharp;

namespace LogisticaBackend.Tests;

/// <summary>Fase 3, A05: dHash de 64 bits con imágenes generadas.</summary>
public class HashPerceptualTests
{
    /// <summary>
    /// Una "factura" generada: encabezado, logo, tabla y total en posiciones que dependen de la
    /// semilla. Dos semillas distintas son dos documentos distintos.
    /// </summary>
    private static SKBitmap Factura(int semilla, int ancho = 900, int alto = 1200)
    {
        var azar = new Random(semilla);
        var bmp = new SKBitmap(ancho, alto);
        using var lienzo = new SKCanvas(bmp);
        lienzo.Clear(SKColors.White);
        using var pincel = new SKPaint { IsAntialias = true };

        // Bloques oscuros de tamaño y posición propios del documento (logo, sello, tabla, total).
        for (var i = 0; i < 6; i++)
        {
            var gris = (byte)azar.Next(0, 160);
            pincel.Color = new SKColor(gris, gris, gris);
            var x = azar.Next(0, ancho - 200);
            var y = azar.Next(0, alto - 150);
            lienzo.DrawRect(x, y, azar.Next(120, 420), azar.Next(80, 300), pincel);
        }
        // Renglones de texto.
        pincel.Color = SKColors.Black;
        for (var y = 80; y < alto; y += azar.Next(30, 70))
        {
            lienzo.DrawRect(azar.Next(20, 120), y, azar.Next(200, ancho - 160), 8, pincel);
        }
        return bmp;
    }

    private static byte[] Codificar(SKBitmap bmp, SKEncodedImageFormat formato, int calidad)
    {
        using var imagen = SKImage.FromBitmap(bmp);
        using var datos = imagen.Encode(formato, calidad);
        return datos.ToArray();
    }

    private static SKBitmap Redimensionar(SKBitmap bmp, double factor) =>
        bmp.Resize(new SKImageInfo((int)(bmp.Width * factor), (int)(bmp.Height * factor)), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(42)]
    public void MismaFotoRecomprimidaYRedimensionada_Coincide(int semilla)
    {
        using var original = Factura(semilla);
        var png = Codificar(original, SKEncodedImageFormat.Png, 100);
        using var reducida = Redimensionar(original, 0.55);
        var jpeg = Codificar(reducida, SKEncodedImageFormat.Jpeg, 45);

        var a = HashPerceptual.Calcular(png)!.Value;
        var b = HashPerceptual.Calcular(jpeg)!.Value;
        HashPerceptual.Distancia(a, b).ShouldBeLessThanOrEqualTo(6);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(3, 4)]
    [InlineData(7, 42)]
    public void DosFacturasDistintas_NoCoinciden(int semillaA, int semillaB)
    {
        using var a = Factura(semillaA);
        using var b = Factura(semillaB);
        var hashA = HashPerceptual.Calcular(Codificar(a, SKEncodedImageFormat.Jpeg, 85))!.Value;
        var hashB = HashPerceptual.Calcular(Codificar(b, SKEncodedImageFormat.Jpeg, 85))!.Value;
        HashPerceptual.Distancia(hashA, hashB).ShouldBeGreaterThan(6);
    }

    [Fact]
    public void NoEsImagen_Null()
    {
        HashPerceptual.Calcular([0xFF, 0xD8, 0xFF, 1, 2, 3]).ShouldBeNull();      // JPEG falso
        HashPerceptual.Calcular("%PDF-1.7"u8.ToArray()).ShouldBeNull();
        HashPerceptual.Calcular([]).ShouldBeNull();
    }

    [Fact]
    public void Distancia_CuentaLosBitsDistintos()
    {
        HashPerceptual.Distancia(0, 0).ShouldBe(0);
        HashPerceptual.Distancia(0b1011, 0b0001).ShouldBe(2);
        HashPerceptual.Distancia(-1, 0).ShouldBe(64);
    }

    [Fact]
    public void EsImagen_SoloJpegYPng()
    {
        HashPerceptual.EsImagen("image/jpeg").ShouldBeTrue();
        HashPerceptual.EsImagen("image/png").ShouldBeTrue();
        HashPerceptual.EsImagen("image/heic").ShouldBeFalse();
        HashPerceptual.EsImagen("application/pdf").ShouldBeFalse();
    }

    [Fact]
    public void FotosConZonasPlanas_LaCopiaSiempreCoincideYLasDistintasNo()
    {
        // Fotos (semilla fija) con mucho fondo plano (como el papel): sin el promedio por celdas y el margen de luma,
        // una de cada cuatro copias quedaba a más de 6 bits.
        for (var i = 0; i < 50; i++)
        {
            var foto = LogisticaBackend.Tests.LecturaSoportes.ImagenesQr.FotoDeSemilla($"hash-{i}-a");
            using var original = SKBitmap.Decode(foto);
            using var reducida = Redimensionar(original, 0.6);
            var copia = Codificar(reducida, SKEncodedImageFormat.Jpeg, 45);
            HashPerceptual.Distancia(HashPerceptual.Calcular(foto)!.Value, HashPerceptual.Calcular(copia)!.Value).ShouldBeLessThanOrEqualTo(6);

            var otra = LogisticaBackend.Tests.LecturaSoportes.ImagenesQr.FotoDeSemilla($"hash-{i}-b");
            HashPerceptual.Distancia(HashPerceptual.Calcular(foto)!.Value, HashPerceptual.Calcular(otra)!.Value).ShouldBeGreaterThan(6);
        }
    }
}
