using LogisticaBackend.Services;
using LogisticaBackend.Services.Expedientes;
using LogisticaBackend.Services.LecturaSoportes;
using LogisticaBackend.Tests.LecturaSoportes;
using Shouldly;
using SkiaSharp;

namespace LogisticaBackend.Tests;

/// <summary>H31: el tope de megapixeles se revisa con el encabezado y las imágenes se decodifican ya reducidas.</summary>
public class ImagenSeguraTests
{
    [Fact]
    public void ImagenEnorme_PasaDelTopeYNadieLaAbre()
    {
        var bomba = ImagenesQr.PngEnorme(12_000, 12_000); // 144 MP
        bomba.Length.ShouldBeLessThan(50_000);

        ImagenSegura.PasaDelTope(bomba).ShouldBeTrue();
        ImagenSegura.Decodificar(bomba, 1000).ShouldBeNull();
        HashPerceptual.Calcular(bomba).ShouldBeNull();
        DecodificadorQr.Leer(bomba).ShouldBeNull();
        ExpedienteService.Miniatura(bomba).ShouldBeNull();
    }

    [Theory]
    [InlineData(8_000, 5_000, false)] // 40 MP exactos
    [InlineData(8_000, 5_001, true)]
    [InlineData(60_000, 60_000, true)] // 3.600 MP: más que un int
    public void Png_TopeSinEscalado(int ancho, int alto, bool pasa) =>
        ImagenSegura.PasaDelTope(ImagenesQr.SoloEncabezadoPng(ancho, alto)).ShouldBe(pasa);

    [Theory]
    [InlineData(12_000, 10_000, false)] // 120 MP exactos
    [InlineData(12_000, 10_001, true)]
    public void Jpeg_TopeConEscalado(int ancho, int alto, bool pasa) =>
        ImagenSegura.PasaDelTope(ImagenesQr.JpegLiso(ancho, alto, progresivo: false)).ShouldBe(pasa);

    /// <summary>Progresivo, o secuencial con cada componente aparte: libjpeg guarda la imagen entera, así que usan el tope menor.</summary>
    [Theory]
    [InlineData(8_000, 5_000, true, false, false)]
    [InlineData(8_000, 5_008, true, false, true)]
    [InlineData(8_000, 5_000, false, true, false)]
    [InlineData(8_000, 5_008, false, true, true)]
    public void JpegQueNoVaPorFilas_UsaElTopeSinEscalado(int ancho, int alto, bool progresivo, bool porComponente, bool pasa) =>
        ImagenSegura.PasaDelTope(ImagenesQr.JpegLiso(ancho, alto, progresivo, porComponente)).ShouldBe(pasa);

    /// <summary>WebP no llega hasta aquí (el almacén y el panel no lo aceptan), pero si llegara usa el tope menor.</summary>
    [Fact]
    public void Webp_UsaElTopeSinEscalado()
    {
        using var bitmap = new SKBitmap(1500, 1000);
        using var imagen = SKImage.FromBitmap(bitmap);
        using var webp = imagen.Encode(SKEncodedImageFormat.Webp, 80);
        ImagenSegura.PasaDelTope(webp.ToArray(), new() { MaxMegapixeles = 2, MaxMegapixelesSinEscalado = 1 }).ShouldBeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void JpegLiso_SeDecodificaReducido(bool progresivo)
    {
        using var reducida = ImagenSegura.Decodificar(ImagenesQr.JpegLiso(4_000, 3_000, progresivo), 1000)!;
        (reducida.Width, reducida.Height).ShouldBe((1000, 750));
        reducida.GetPixel(500, 700).ShouldBe(new SKColor(128, 128, 128));
    }

    [Fact]
    public void LoQueNoEsImagen_NoPasaDelTopeNiSeDecodifica()
    {
        ImagenSegura.PasaDelTope("%PDF-1.7"u8.ToArray()).ShouldBeFalse();
        ImagenSegura.Decodificar("%PDF-1.7"u8.ToArray(), 100).ShouldBeNull();
        ImagenSegura.Decodificar([], 100).ShouldBeNull();
    }

    [Fact]
    public void Foto108Megapixeles_SeAceptaYSuQrSeLee()
    {
        var texto = ImagenesQr.TextoConClaves(cufe: ImagenesQr.Cufe("108mp"));
        var foto = ImagenesQr.FotoGrandeConQr(texto, 12_000, 9_000, SKEncodedImageFormat.Jpeg);

        ImagenSegura.PasaDelTope(foto).ShouldBeFalse();
        DecodificadorQr.Leer(foto).ShouldBe(texto);
        HashPerceptual.Calcular(foto).ShouldNotBeNull();
        ExpedienteService.Miniatura(foto).ShouldNotBeNull();
        using var reducida = ImagenSegura.Decodificar(foto, 2000)!;
        (reducida.Width, reducida.Height).ShouldBe((2000, 1500));
    }

    /// <summary>Un QR de 110 pixeles a 2.000 de lado no se lee; a 4.000, sí.</summary>
    [Fact]
    public void QrPequeno_SeEncuentraEnLaVersionDe4000()
    {
        var texto = ImagenesQr.TextoConClaves(cufe: ImagenesQr.Cufe("qr-pequeno"));
        var foto = ImagenesQr.FotoGrandeConQr(texto, 12_000, 9_000, SKEncodedImageFormat.Jpeg, divisor: 18);

        DecodificadorQr.Leer(foto).ShouldBe(texto);
        using var en2000 = ImagenSegura.Decodificar(foto, 2000)!;
        using var imagen = SKImage.FromBitmap(en2000);
        using var png = imagen.Encode(SKEncodedImageFormat.Png, 100);
        DecodificadorQr.Leer(png.ToArray()).ShouldBeNull();
    }

    /// <summary>El PNG no sabe reducirse al decodificar: se abre por franjas y debe quedar igual que entero.</summary>
    [Fact]
    public void PngGrande_PorFranjas_SeLeeElQrYSePareceALaImagenCompleta()
    {
        var texto = ImagenesQr.TextoConClaves(cufe: ImagenesQr.Cufe("png-franjas"));
        var png = ImagenesQr.FotoGrandeConQr(texto, 8_000, 5_000, SKEncodedImageFormat.Png); // 40 MP, 3 franjas

        DecodificadorQr.Leer(png).ShouldBe(texto);

        using var porFranjas = ImagenSegura.Decodificar(png, 1000)!;
        (porFranjas.Width, porFranjas.Height).ShouldBe((1000, 625));
        using var completa = SKBitmap.Decode(png);
        using var esperada = completa.Resize(new SKImageInfo(1000, 625, SKColorType.Rgba8888, SKAlphaType.Premul),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        var (a, b) = (porFranjas.GetPixelSpan().ToArray(), esperada.GetPixelSpan().ToArray());
        var diferencia = a.Zip(b, (x, y) => (double)Math.Abs(x - y)).Average();
        diferencia.ShouldBeLessThan(2);
    }
}
