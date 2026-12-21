using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Domain.Services;
using LogisticaBackend.Services.LecturaSoportes;
using Shouldly;

namespace LogisticaBackend.Tests.LecturaSoportes;

/// <summary>Bloque 6 de la fase 2: DV del NIT, formatos del QR de la DIAN y decodificación de imágenes.</summary>
public class LecturaSoportesUnitTests
{
    // ------------------------------------------------------------------ DV del NIT (módulo 11)

    [Theory]
    [InlineData("900123456", 8)]
    [InlineData("800197268", 4)]  // NIT público de la DIAN
    [InlineData("91", 0)]         // residuo 0 → DV 0
    [InlineData("4", 1)]          // residuo 1 → DV 1
    public void NitDian_CalculaElDv(string nit, int dv)
    {
        NitDian.CalcularDv(nit).ShouldBe(dv);
        NitDian.EsDvValido(nit, dv).ShouldBeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("90012345A")]
    [InlineData("1234567890123456")] // 16 dígitos
    public void NitDian_NitInvalido_SinDv(string? nit) => NitDian.CalcularDv(nit).ShouldBeNull();

    [Fact]
    public void NitDian_DvEquivocado_NoEsValido() => NitDian.EsDvValido("900123456", 7).ShouldBeFalse();

    [Theory]
    [InlineData("900.123.456-8", "900123456", 8)]
    [InlineData("900123456-8", "900123456", 8)]
    [InlineData(" 900 123 456 ", "900123456", null)]
    [InlineData("NIT 900123456", "900123456", null)]
    public void NitDian_Separar(string texto, string nit, int? dv)
    {
        var r = NitDian.Separar(texto);
        r.ShouldNotBeNull();
        r.Value.Nit.ShouldBe(nit);
        r.Value.DvEscrito.ShouldBe(dv);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("123")]
    [InlineData("900123456-XY")]
    public void NitDian_Separar_Invalido(string? texto) => NitDian.Separar(texto).ShouldBeNull();

    // ------------------------------------------------------------------ QR de la DIAN

    [Fact]
    public void Qr_FormatoConClaves_ExtraeNitValorFechaYCufe()
    {
        var cufe = ImagenesQr.Cufe("factura-1");
        var datos = QrFacturaDian.Interpretar(ImagenesQr.TextoConClaves(total: 1_785_000m, cufe: cufe, numero: "SETP990000002"));

        datos.ShouldNotBeNull();
        datos.NumeroFactura.ShouldBe("SETP990000002");
        datos.Fecha.ShouldBe(new DateOnly(2026, 11, 2));
        datos.NitEmisor.ShouldBe("900123456");
        datos.DvEmisor.ShouldBe(8);
        datos.ValorTotal.ShouldBe(1_785_000m);
        datos.Cufe.ShouldBe(cufe);
        datos.DvValido.ShouldBeTrue();
        datos.Completo.ShouldBeTrue();
    }

    [Fact]
    public void Qr_FormatoConClaves_EnUnaLineaConIgualYMinusculas()
    {
        var cufe = ImagenesQr.Cufe("factura-2");
        var datos = QrFacturaDian.Interpretar($"numfac=FE1 fecfac=2026-11-03 nitfac=800197268 valtolfac=52000.50 cufe={cufe.ToUpperInvariant()}");

        datos.ShouldNotBeNull();
        datos.NitEmisor.ShouldBe("800197268");
        datos.DvEmisor.ShouldBe(4);
        datos.ValorTotal.ShouldBe(52_000.50m);
        datos.Cufe.ShouldBe(cufe); // en minúsculas
    }

    [Fact]
    public void Qr_SoloUrl_TraeElCufePeroNoEstaCompleto()
    {
        var cufe = ImagenesQr.Cufe("factura-3");
        var datos = QrFacturaDian.Interpretar(ImagenesQr.Url(cufe));

        datos.ShouldNotBeNull();
        datos.Cufe.ShouldBe(cufe);
        datos.NitEmisor.ShouldBeNull();
        datos.ValorTotal.ShouldBeNull();
        datos.Completo.ShouldBeFalse();
    }

    [Fact]
    public void Qr_ConDvEscritoEquivocado_NoEstaCompleto()
    {
        var datos = QrFacturaDian.Interpretar(ImagenesQr.TextoConClaves(nit: "900123456-3"));
        datos.ShouldNotBeNull();
        datos.DvValido.ShouldBeFalse();
        datos.Completo.ShouldBeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://ejemplo.com/promo?codigo=ABC")]
    [InlineData("Gracias por su compra")]
    public void Qr_TextoQueNoEsFactura_DevuelveNull(string? texto) => QrFacturaDian.Interpretar(texto).ShouldBeNull();

    // ------------------------------------------------------------------ decodificación de imágenes

    [Fact]
    public void DecodificadorQr_LeeUnPngGeneradoEnLaPrueba()
    {
        var texto = ImagenesQr.TextoConClaves();
        DecodificadorQr.Leer(ImagenesQr.Png(texto)).ShouldBe(texto);
    }

    [Fact]
    public void DecodificadorQr_LeeElQrDentroDeUnaFotoJpeg()
    {
        var texto = ImagenesQr.Url(ImagenesQr.Cufe("foto"));
        DecodificadorQr.Leer(ImagenesQr.FotoConQr(texto)).ShouldBe(texto);
    }

    [Fact]
    public void DecodificadorQr_FotoSinQr_DevuelveNull() =>
        DecodificadorQr.Leer(ImagenesQr.FotoSinQr()).ShouldBeNull();

    [Fact]
    public void DecodificadorQr_BytesQueNoSonImagen_DevuelveNull() =>
        DecodificadorQr.Leer("%PDF-1.7 no es una imagen"u8.ToArray()).ShouldBeNull();

    [Theory]
    [InlineData("image/jpeg", true)]
    [InlineData("image/png", true)]
    [InlineData("image/webp", true)]
    [InlineData("application/pdf", true)]
    [InlineData("image/heic", false)]
    public void DecodificadorQr_JpegPngWebpYPdf(string tipo, bool esperado) => DecodificadorQr.PuedeLeer(tipo).ShouldBe(esperado);

    [Fact]
    public void DecodificadorQr_LeeElQrDeUnaFotoWebp()
    {
        var texto = ImagenesQr.TextoConClaves(cufe: ImagenesQr.Cufe("webp"));
        DecodificadorQr.Leer(ImagenesQr.WebpConQr(texto)).ShouldBe(texto);
    }

    [Fact]
    public void DecodificadorQr_LeeElQrDeUnPdfEscaneado()
    {
        var texto = ImagenesQr.TextoConClaves(cufe: ImagenesQr.Cufe("pdf"));
        DecodificadorQr.Leer(ImagenesQr.PdfConQr(texto)).ShouldBe(texto);
    }

    [Fact]
    public void DecodificadorQr_BuscaElQrHastaLaQuintaPaginaDelPdf()
    {
        var texto = ImagenesQr.TextoConClaves(cufe: ImagenesQr.Cufe("pdf5"));
        DecodificadorQr.Leer(ImagenesQr.PdfConQr(texto, paginas: 6, paginaConQr: 5)).ShouldBe(texto);
        // La sexta página no se rasteriza: tope de 5 por PDF para no gastar CPU en documentos largos.
        DecodificadorQr.Leer(ImagenesQr.PdfConQr(texto, paginas: 6, paginaConQr: 6)).ShouldBeNull();
    }

    [Fact]
    public void DecodificadorQr_PdfSinQr_DevuelveNull() =>
        DecodificadorQr.Leer(ImagenesQr.PdfConQr("", paginas: 2, paginaConQr: 0)).ShouldBeNull();

    // ------------------------------------------------------------------ Azure

    [Theory]
    [InlineData(TipoSoporte.FacturaElectronica, "prebuilt-invoice")]
    [InlineData(TipoSoporte.TiquetePeaje, "prebuilt-receipt")]
    [InlineData(TipoSoporte.ReciboPOS, "prebuilt-receipt")]
    public void Azure_ModeloSegunElTipo(TipoSoporte tipo, string modelo) => LectorDocumentosAzure.Modelo(tipo).ShouldBe(modelo);
}
