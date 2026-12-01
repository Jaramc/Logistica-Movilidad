using LogisticaBackend.Services.Expedientes;
using PdfSharp.Pdf.IO;
using Shouldly;
using SkiaSharp;

namespace LogisticaBackend.Tests;

/// <summary>Fase 3, bloque 4: JSON canónico, hash, fuentes incrustadas y PDF del expediente (sin base de datos).</summary>
public class ExpedienteTests
{
    public static DatosExpediente Datos(string justificacion = "Revisado.") => new(
        JsonExpediente.VersionFormato, 1,
        new ExpedienteDatosViaje(10, 501, new ExpedienteConductor(3, "C01", "CONDUCTOR DE PRUEBA ÑANDÚ"), 4, "JYP108", "BOGOTA", "MEDELLIN",
            "CLIENTE EJEMPLO", "MAN-01", 6_976_800m, new DateOnly(2026, 6, 13), new DateOnly(2026, 6, 19), "Soportes"),
        [new ExpedienteSoporte(21, 601, "FacturaElectronica", "ACPM", "ACPM", 1_500_000m, 1_500_000m, 1_500_000m, null, "ESTACION",
            "900123456", "8", new string('c', 96), "FE-1", new DateOnly(2026, 6, 14), "QR", false, Guid.Empty,
            new DateTime(2026, 6, 20, 15, 0, 0, DateTimeKind.Utc), [new ExpedienteFoto(31, new string('a', 64), "image/jpeg")])],
        [new ExpedienteTraslado(41, new DateOnly(2026, 6, 13), 2_800_000m, "Transferencia")],
        [new ExpedienteJustificacion(51, "PARQUEO", 50_000m, "Parqueadero sin factura.", null, new DateTime(2026, 6, 20, 16, 0, 0, DateTimeKind.Utc))],
        new ExpedienteConciliacion([new ExpedienteCategoria("ACPM", 1_500_000m, 1_500_000m, 0m, 0m, 0m, 0m)],
            2_869_200m, 2_121_600m, 697_600m, 50_000m, 2_869_200m, 2_800_000m, 69_200m, 2_869_200m, 69_200m),
        [new ExpedienteAlerta(61, "A02", "A02", "Roja", "Aceptada", "Detalle de prueba.", null, Guid.Empty,
            new DateTime(2026, 6, 20, 17, 0, 0, DateTimeKind.Utc), "Revisada.")],
        new ExpedienteAprobacion(Guid.Empty, "ADMINISTRADORA", new DateTime(2026, 6, 21, 13, 30, 0, DateTimeKind.Utc), "Rojo", justificacion, 69_200m, 71));

    public static byte[] Jpeg(int semilla = 1)
    {
        using var bmp = new SKBitmap(1200, 900);
        using (var lienzo = new SKCanvas(bmp))
        {
            lienzo.Clear(SKColors.White);
            using var p = new SKPaint { Color = new SKColor((byte)(semilla * 40 % 255), 60, 90) };
            lienzo.DrawRect(100, 100, 600, 300, p);
        }
        using var img = SKImage.FromBitmap(bmp);
        using var datos = img.Encode(SKEncodedImageFormat.Jpeg, 85);
        return datos.ToArray();
    }

    [Fact]
    public void Json_MismosDatosMismosBytesYHash()
    {
        var a = JsonExpediente.Serializar(Datos());
        var b = JsonExpediente.Serializar(Datos());
        a.ShouldBe(b);
        JsonExpediente.Sha256(a).ShouldBe(JsonExpediente.Sha256(b));
        JsonExpediente.Sha256(a).ShouldMatch("^[0-9a-f]{64}$");
        a.ShouldStartWith("{\"version\":1,\"numero\":1,\"viaje\":{\"id\":10,");
        a.ShouldNotContain("\n");
        a.ShouldContain("\\u00D1AND\\u00DA"); // fuera de ASCII se escapa: los bytes no dependen de la máquina
        a.ShouldContain("\"aprobadoEn\":\"2026-06-21T13:30:00Z\"");
        a.ShouldContain("\"flete\":6976800");
    }

    [Fact]
    public void Json_UnCambioCambiaElHashYNoVerifica()
    {
        var json = JsonExpediente.Serializar(Datos());
        var hash = JsonExpediente.Sha256(json);
        JsonExpediente.Verificar(json, hash).ShouldBeTrue();
        JsonExpediente.Verificar(json.Replace("69200", "79200"), hash).ShouldBeFalse();
        JsonExpediente.Verificar(json + " ", hash).ShouldBeFalse();
        JsonExpediente.Sha256(JsonExpediente.Serializar(Datos("Otra justificación."))).ShouldNotBe(hash);
    }

    [Fact]
    public void Fuentes_IncrustadasParaCualquierFamilia()
    {
        var fuentes = new FuentesExpediente();
        fuentes.ResolveTypeface("Arial", bold: false, italic: false).FaceName.ShouldBe("LiberationSans-Regular");
        fuentes.ResolveTypeface("Courier New", bold: true, italic: true).FaceName.ShouldBe("LiberationSans-Bold");
        fuentes.GetFont("LiberationSans-Regular").Length.ShouldBeGreaterThan(100_000);
        fuentes.GetFont("LiberationSans-Bold").Length.ShouldBeGreaterThan(100_000);
    }

    [Fact]
    public void Pdf_SeGeneraYAbreConPaginasYElHashDelJson()
    {
        var datos = Datos();
        var hash = JsonExpediente.Sha256(JsonExpediente.Serializar(datos));
        var miniatura = ExpedienteService.Miniatura(Jpeg())!;

        var pdf = PdfExpediente.Generar(datos, hash, [new MiniaturaExpediente(21, miniatura)]);

        System.Text.Encoding.ASCII.GetString(pdf, 0, 5).ShouldBe("%PDF-");
        using var documento = PdfReader.Open(new MemoryStream(pdf), PdfDocumentOpenMode.Import);
        documento.PageCount.ShouldBeGreaterThan(0);
        documento.Info.Subject.ShouldContain(hash);
        documento.Info.Title.ShouldBe("Expediente del viaje 10");
    }

    [Fact]
    public void Pdf_SinSoportesNiAlertasNiFotos()
    {
        var datos = Datos() with { Soportes = [], Alertas = [], Justificaciones = [] };
        var pdf = PdfExpediente.Generar(datos, new string('0', 64), []);
        using var documento = PdfReader.Open(new MemoryStream(pdf), PdfDocumentOpenMode.Import);
        documento.PageCount.ShouldBe(1);
    }

    [Fact]
    public void Miniatura_ReduceYNoEsImagenDaNull()
    {
        var mini = ExpedienteService.Miniatura(Jpeg())!;
        using var bmp = SKBitmap.Decode(mini);
        bmp.Width.ShouldBe(ExpedienteService.AnchoMiniatura);
        bmp.Height.ShouldBe(360);
        ExpedienteService.Miniatura("%PDF-1.7"u8.ToArray()).ShouldBeNull();
    }
}
