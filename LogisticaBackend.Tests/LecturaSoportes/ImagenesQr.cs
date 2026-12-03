using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using LogisticaBackend.Services.LecturaSoportes;
using SkiaSharp;
using ZXing;
using ZXing.Common;

namespace LogisticaBackend.Tests.LecturaSoportes;

/// <summary>
/// Genera en la prueba fotos con un QR (o sin él) y textos sintéticos de facturas de la DIAN. Datos
/// ficticios y deterministas: la misma prueba genera siempre los mismos bytes. La base de pruebas es
/// compartida, y con fotos al azar dos podían parecerse por casualidad y disparar A05.
/// </summary>
public static class ImagenesQr
{
    /// <summary>CUFE ficticio de 96 caracteres hexadecimales (SHA-384 de una semilla).</summary>
    public static string Cufe(string semilla) => Convert.ToHexStringLower(SHA384.HashData(Encoding.UTF8.GetBytes(semilla)));

    /// <summary>
    /// Texto del QR con claves, como lo imprime una factura electrónica (formato 1). Sin número, sale
    /// de los demás datos (cada prueba usa su propio CUFE): la base de pruebas es compartida y dos facturas con el mismo NIT y número
    /// son un duplicado (A04).
    /// </summary>
    /// <param name="comprador">DocAdq: por defecto consumidor final (A07 la marca si la empresa está configurada).</param>
    public static string TextoConClaves(string nit = "900123456", decimal total = 18_700m, string? cufe = null, string? numero = null, string fecha = "2026-11-02",
        string comprador = "222222222222") =>
        Texto(nit, total, cufe, numero ?? $"SETP{Azar($"{nit}|{total}|{cufe}|{fecha}|{comprador}").Next(100_000_000, 999_999_999)}", fecha, comprador);

    private static string Texto(string nit, decimal total, string? cufe, string numero, string fecha, string comprador) =>
        $"""
        NumFac: {numero}
        FecFac: {fecha}
        HorFac: 10:53:10-05:00
        NitFac: {nit}
        DocAdq: {comprador}
        ValFac: {total - 2_985.71m:0.00}
        ValIva: 2985.71
        ValOtroIm: 0.00
        ValTolFac: {total:0.00}
        CUFE: {cufe ?? Cufe(numero)}
        QRCode: https://catalogo-vpfe.dian.gov.co/document/searchqr?documentkey={cufe ?? Cufe(numero)}
        """.Replace(",", ".", StringComparison.Ordinal);

    /// <summary>Solo la URL de consulta (formato 2).</summary>
    public static string Url(string cufe) => $"https://catalogo-vpfe.dian.gov.co/document/searchqr?documentkey={cufe}";

    /// <summary>PNG con solo el QR.</summary>
    public static byte[] Png(string texto, int lado = 400)
    {
        using var qr = Qr(texto, lado);
        return Codificar(qr, SKEncodedImageFormat.Png);
    }

    /// <summary>"Foto" JPEG de un tiquete: fondo gris con ruido y el QR en una esquina, con margen variable. El fondo sale del texto y del margen.</summary>
    public static byte[] FotoConQr(string texto, int margen = 120, int ancho = 1200, int alto = 1600)
    {
        using var foto = Fondo(ancho, alto, Azar($"{texto}|{margen}"));
        using var qr = Qr(texto, 420);
        using (var lienzo = new SKCanvas(foto))
        {
            lienzo.DrawImage(SKImage.FromBitmap(qr), margen, alto - 420 - margen, new SKSamplingOptions(SKFilterMode.Nearest));
        }
        return Codificar(foto, SKEncodedImageFormat.Jpeg);
    }

    private static readonly Lock Candado = new();
    private static readonly Dictionary<string, long> HashPorSemilla = [];

    /// <summary>
    /// JPEG sin ningún QR, con semilla fija: archivo + prueba + <paramref name="foto"/>. Falla si la
    /// semilla se repite o si la foto se parece a la de otra prueba, y dice a cuál.
    /// </summary>
    /// <param name="prueba">La prueba que la pide. Un método auxiliar debe pasar el nombre de quien lo llama.</param>
    /// <param name="foto">Distingue las fotos de una misma prueba.</param>
    public static byte[] FotoSinQr([CallerMemberName] string prueba = "", string foto = "1", [CallerFilePath] string archivo = "")
    {
        var semilla = $"{archivo.Split('/', '\\')[^1]}|{prueba}|{foto}";
        var bytes = FotoDeSemilla(semilla);
        var hash = HashPerceptual.Calcular(bytes)!.Value;
        lock (Candado)
        {
            if (HashPorSemilla.ContainsKey(semilla))
                throw new InvalidOperationException($"La semilla de foto '{semilla}' se usó dos veces: pase otro valor en 'foto'.");
            foreach (var (otra, hashOtra) in HashPorSemilla)
            {
                if (HashPerceptual.Distancia(hash, hashOtra) <= DistanciaMinima)
                    throw new InvalidOperationException($"Las fotos de prueba '{semilla}' y '{otra}' se parecen (A05): cambie el valor de 'foto' en una.");
            }
            HashPorSemilla[semilla] = hash;
        }
        return bytes;
    }

    /// <summary>Dos fotos de prueba a esta distancia o menos dispararían A05 (umbral por defecto: 6 bits).</summary>
    private const int DistanciaMinima = 6;

    /// <summary>La foto de una semilla, sin control de repetidas (para pruebas que no tocan la base).</summary>
    public static byte[] FotoDeSemilla(string semilla, int ancho = 800, int alto = 600)
    {
        var azar = Azar(semilla);
        using var foto = Fondo(ancho, alto, azar);
        // Bloques grandes según la semilla: cada semilla es otro "documento" para el hash perceptual (A05). Sin
        // ellos, todas las fotos de prueba se parecen y A05 las junta entre pruebas (la base es compartida).
        using (var lienzo = new SKCanvas(foto))
        using (var pincel = new SKPaint())
        {
            for (var i = 0; i < 6; i++)
            {
                var gris = (byte)azar.Next(0, 200);
                pincel.Color = new SKColor(gris, gris, gris);
                lienzo.DrawRect(azar.Next(0, ancho - 150), azar.Next(0, alto - 120),
                    azar.Next(100, ancho / 2), azar.Next(80, alto / 2), pincel);
            }
        }
        return Codificar(foto, SKEncodedImageFormat.Jpeg);
    }

    private static SKBitmap Qr(string texto, int lado)
    {
        var escritor = new ZXing.SkiaSharp.BarcodeWriter
        {
            Format = BarcodeFormat.QR_CODE,
            Options = new EncodingOptions { Width = lado, Height = lado, Margin = 2 },
        };
        return escritor.Write(texto);
    }

    private static Random Azar(string semilla) =>
        new(BinaryPrimitives.ReadInt32LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(semilla))));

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

    private static byte[] Codificar(SKBitmap bitmap, SKEncodedImageFormat formato)
    {
        using var imagen = SKImage.FromBitmap(bitmap);
        using var datos = imagen.Encode(formato, 92);
        return datos.ToArray();
    }
}
