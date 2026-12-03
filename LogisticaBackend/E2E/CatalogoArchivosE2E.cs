using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text.Json;
using Azure.AI.FormRecognizer.DocumentAnalysis;
using LogisticaBackend.Configuration;
using Microsoft.Extensions.Options;
using SkiaSharp;
using ZXing;
using ZXing.Common;

namespace LogisticaBackend.E2E;

/// <summary>Un archivo de prueba del entorno E2E.</summary>
/// <param name="Nombre">Nombre con el que la prueba lo pide (y lo sube).</param>
/// <param name="Lectura">Fixture JSON de Azure en LogisticaBackend.Tests/Fixtures, o null si Azure no lo lee.</param>
public sealed record ArchivoE2E(string Nombre, string ContentType, byte[] Contenido, string Sha256, string? Lectura);

/// <summary>
/// Archivos ficticios del entorno E2E. La prueba los pide por nombre (GET /api/_e2e/archivos/{nombre}),
/// los sube por la interfaz o por el falso de SharePoint, y el falso de Azure los reconoce por su
/// SHA-256 y responde con su fixture. Las imágenes se generan aquí de forma determinista (semilla
/// fija): ningún binario ni dato real vive en el repositorio.
/// </summary>
public sealed class CatalogoArchivosE2E
{
    /// <summary>Modelo de planillas que espera <see cref="Services.PlanillaOcrService"/> por defecto.</summary>
    public const string ModeloPlanilla = "planillas-gastos-v1";

    /// <summary>NIT ficticio del vendedor de la factura de prueba.</summary>
    public const string NitVendedorFactura = "800222333";

    private readonly Lazy<FrozenDictionary<string, ArchivoE2E>> _porNombre;
    private readonly Lazy<FrozenDictionary<string, ArchivoE2E>> _porHash;
    private readonly string _rutaFixtures;

    public CatalogoArchivosE2E(IOptions<OpcionesE2E> opciones, IOptions<EmpresaOptions> empresa)
    {
        _rutaFixtures = opciones.Value.RutaFixtures;
        // La factura va a nombre de la empresa configurada: así no dispara A07.
        var nitEmpresa = string.IsNullOrWhiteSpace(empresa.Value.Nit) ? "900123456" : empresa.Value.Nit.Trim();
        _porNombre = new(() => Generar(nitEmpresa).ToFrozenDictionary(a => a.Nombre, StringComparer.Ordinal));
        _porHash = new(() => _porNombre.Value.Values.ToFrozenDictionary(a => a.Sha256, StringComparer.Ordinal));
    }

    public IReadOnlyCollection<ArchivoE2E> Todos => _porNombre.Value.Values;

    public ArchivoE2E? PorNombre(string nombre) => _porNombre.Value.GetValueOrDefault(nombre);

    public ArchivoE2E? PorContenido(byte[] contenido) =>
        _porHash.Value.GetValueOrDefault(Convert.ToHexStringLower(SHA256.HashData(contenido)));

    /// <summary>Lectura de Azure del fixture. Null si el archivo no tiene lectura.</summary>
    public AnalyzeResult? Lectura(ArchivoE2E archivo)
    {
        if (archivo.Lectura is null) return null;
        var ruta = Path.Combine(_rutaFixtures, archivo.Lectura);
        using var json = JsonDocument.Parse(File.ReadAllText(ruta));
        return AnalisisAzureJson.Convertir(json.RootElement);
    }

    /// <summary>Verifica al arrancar que cada fixture referenciado exista.</summary>
    public void VerificarFixtures()
    {
        foreach (var lectura in _porNombre.Value.Values.Select(a => a.Lectura).OfType<string>())
        {
            var ruta = Path.Combine(_rutaFixtures, lectura);
            if (!File.Exists(ruta))
            {
                throw new InvalidOperationException($"E2E: no existe el fixture {lectura} en E2E:RutaFixtures.");
            }
        }
    }

    private static IEnumerable<ArchivoE2E> Generar(string nitEmpresa)
    {
        yield return Jpeg("planilla_01.jpg", Planilla(semilla: 1), "planilla_real_01.azure.json");
        yield return Jpeg("factura_qr_01.jpg", FotoConQr(TextoQr(
            numero: "SETP990000101", nit: NitVendedorFactura, comprador: nitEmpresa, total: 120_000m, fecha: "2026-11-02"), semilla: 11),
            "soporte_factura_qr_01.azure.json");
        yield return Jpeg("peaje_01.jpg", FotoSinQr(semilla: 21), "soporte_peaje_01.azure.json");
        yield return Jpeg("recibo_01.jpg", FotoSinQr(semilla: 31), null);
        // H15: dos tiquetes legítimos de la misma caseta: mismo formato, distinto número, valor y fecha.
        yield return Jpeg("caseta_01.jpg", TiqueteCaseta("0041873", "18700", "02112026"), "soporte_caseta_01.azure.json");
        yield return Jpeg("caseta_02.jpg", TiqueteCaseta("0052964", "23900", "04112026"), "soporte_caseta_02.azure.json");
        // Sin fixture: Azure no lo reconoce y responde como si lo hubiera rechazado.
        yield return Jpeg("desconocido_01.jpg", FotoSinQr(semilla: 41), null);
    }

    private static ArchivoE2E Jpeg(string nombre, byte[] contenido, string? lectura) =>
        new(nombre, "image/jpeg", contenido, Convert.ToHexStringLower(SHA256.HashData(contenido)), lectura);

    /// <summary>Texto del QR de una factura electrónica (formato con claves). Datos ficticios.</summary>
    public static string TextoQr(string numero, string nit, string comprador, decimal total, string fecha)
    {
        var cufe = Convert.ToHexStringLower(SHA384.HashData(System.Text.Encoding.UTF8.GetBytes("e2e-" + numero)));
        var iva = Math.Round(total * 0.19m / 1.19m, 2);
        return string.Join('\n',
            $"NumFac: {numero}",
            $"FecFac: {fecha}",
            "HorFac: 10:53:10-05:00",
            $"NitFac: {nit}",
            $"DocAdq: {comprador}",
            FormattableString.Invariant($"ValFac: {total - iva:0.00}"),
            FormattableString.Invariant($"ValIva: {iva:0.00}"),
            "ValOtroIm: 0.00",
            FormattableString.Invariant($"ValTolFac: {total:0.00}"),
            $"CUFE: {cufe}",
            $"QRCode: https://catalogo-vpfe.dian.gov.co/document/searchqr?documentkey={cufe}");
    }

    private static byte[] Planilla(int semilla)
    {
        var azar = new Random(semilla);
        using var hoja = new SKBitmap(1200, 1600);
        using (var lienzo = new SKCanvas(hoja))
        using (var pincel = new SKPaint { Color = new SKColor(60, 60, 60), StrokeWidth = 2 })
        {
            lienzo.Clear(new SKColor(250, 250, 245));
            for (var fila = 0; fila < 31; fila++)
            {
                var y = 120 + fila * 45;
                lienzo.DrawLine(80, y, 1120, y, pincel);
                // "Escritura" a mano: trazos al azar en cada renglón.
                for (var i = 0; i < 3; i++)
                {
                    var x = azar.Next(100, 1000);
                    lienzo.DrawLine(x, y - 30, x + azar.Next(40, 120), y - azar.Next(5, 25), pincel);
                }
            }
        }
        return Codificar(hoja);
    }

    private static byte[] FotoConQr(string texto, int semilla)
    {
        using var foto = Fondo(1200, 1600, new Random(semilla));
        var escritor = new ZXing.SkiaSharp.BarcodeWriter
        {
            Format = BarcodeFormat.QR_CODE,
            Options = new EncodingOptions { Width = 420, Height = 420, Margin = 2 },
        };
        using var qr = escritor.Write(texto);
        using (var lienzo = new SKCanvas(foto))
        using (var imagenQr = SKImage.FromBitmap(qr))
        {
            lienzo.DrawImage(imagenQr, 120, 1600 - 420 - 120, new SKSamplingOptions(SKFilterMode.Nearest));
        }
        return Codificar(foto);
    }

    /// <summary>Foto sin QR. Bloques grandes según la semilla: cada semilla es otro "documento" para A05.</summary>
    private static byte[] FotoSinQr(int semilla)
    {
        var azar = new Random(semilla);
        using var foto = Fondo(800, 600, azar);
        using (var lienzo = new SKCanvas(foto))
        using (var pincel = new SKPaint())
        {
            for (var i = 0; i < 6; i++)
            {
                var gris = (byte)azar.Next(0, 200);
                pincel.Color = new SKColor(gris, gris, gris);
                lienzo.DrawRect(azar.Next(0, 650), azar.Next(0, 480), azar.Next(100, 400), azar.Next(80, 300), pincel);
            }
        }
        return Codificar(foto);
    }

    /// <summary>
    /// Tiquete de peaje impreso: encabezado, renglones fijos y tres datos (número, valor y fecha) que
    /// cambian. Los dígitos son de siete segmentos para no depender de las fuentes del equipo.
    /// </summary>
    private static byte[] TiqueteCaseta(string numero, string valor, string fecha)
    {
        using var hoja = new SKBitmap(800, 1200);
        using (var lienzo = new SKCanvas(hoja))
        using (var pincel = new SKPaint { Color = new SKColor(50, 50, 50) })
        {
            lienzo.Clear(new SKColor(248, 248, 244));
            lienzo.DrawRect(200, 60, 400, 130, pincel);             // logo de la concesión
            lienzo.DrawRect(120, 230, 560, 22, pincel);             // nombre y NIT
            lienzo.DrawRect(180, 270, 440, 22, pincel);
            var y = 360;
            foreach (var (dato, rotulo) in new[] { (numero, 190), (fecha, 130), (valor, 160) })
            {
                lienzo.DrawRect(80, y + 14, rotulo, 24, pincel);    // rótulo
                for (var i = 0; i < dato.Length; i++) Digito(lienzo, pincel, dato[i] - '0', 400 + i * 38, y);
                y += 130;
            }
            for (var i = 0; i < 6; i++) lienzo.DrawRect(80, 790 + i * 50, 640 - i % 3 * 110, 16, pincel); // texto legal
        }
        return Codificar(hoja);
    }

    // Segmentos a (arriba), b, c, d (abajo), e, f y g (medio) de cada dígito.
    private static readonly string[] SegmentosPorDigito = ["abcdef", "bc", "abged", "abgcd", "fgbc", "afgcd", "afgedc", "abc", "abcdefg", "abcdfg"];

    private static void Digito(SKCanvas lienzo, SKPaint pincel, int digito, float x, float y)
    {
        const float ancho = 26, alto = 52, grosor = 6, medio = alto / 2;
        foreach (var segmento in SegmentosPorDigito[digito])
        {
            lienzo.DrawRect(segmento switch
            {
                'a' => SKRect.Create(x, y, ancho, grosor),
                'b' => SKRect.Create(x + ancho - grosor, y, grosor, medio),
                'c' => SKRect.Create(x + ancho - grosor, y + medio, grosor, medio),
                'd' => SKRect.Create(x, y + alto - grosor, ancho, grosor),
                'e' => SKRect.Create(x, y + medio, grosor, medio),
                'f' => SKRect.Create(x, y, grosor, medio),
                _ => SKRect.Create(x, y + medio - grosor / 2, ancho, grosor),
            }, pincel);
        }
    }

    private static SKBitmap Fondo(int ancho, int alto, Random azar)
    {
        var bitmap = new SKBitmap(ancho, alto);
        using var lienzo = new SKCanvas(bitmap);
        lienzo.Clear(new SKColor(235, 235, 230));
        using var pincel = new SKPaint { Color = new SKColor(90, 90, 90), StrokeWidth = 3 };
        for (var i = 0; i < 40; i++)
        {
            lienzo.DrawLine(azar.Next(ancho), azar.Next(alto / 2), azar.Next(ancho), azar.Next(alto / 2), pincel);
        }
        return bitmap;
    }

    private static byte[] Codificar(SKBitmap bitmap)
    {
        using var imagen = SKImage.FromBitmap(bitmap);
        using var datos = imagen.Encode(SKEncodedImageFormat.Jpeg, 92);
        return datos.ToArray();
    }
}
