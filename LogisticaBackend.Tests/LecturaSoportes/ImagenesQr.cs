using System.Security.Cryptography;
using System.Text;
using SkiaSharp;
using ZXing;
using ZXing.Common;

namespace LogisticaBackend.Tests.LecturaSoportes;

/// <summary>Genera en la prueba fotos con un QR (o sin él) y textos sintéticos de facturas de la DIAN. Datos ficticios.</summary>
public static class ImagenesQr
{
    /// <summary>CUFE ficticio de 96 caracteres hexadecimales (SHA-384 de una semilla).</summary>
    public static string Cufe(string semilla) => Convert.ToHexStringLower(SHA384.HashData(Encoding.UTF8.GetBytes(semilla)));

    /// <summary>
    /// Texto del QR con claves, como lo imprime una factura electrónica (formato 1). Sin número, se
    /// inventa uno único: la base de pruebas es compartida y dos facturas con el mismo NIT y número
    /// son un duplicado (A04).
    /// </summary>
    /// <param name="comprador">DocAdq: por defecto consumidor final (A07 la marca si la empresa está configurada).</param>
    public static string TextoConClaves(string nit = "900123456", decimal total = 18_700m, string? cufe = null, string? numero = null, string fecha = "2026-11-02",
        string comprador = "222222222222") =>
        Texto(nit, total, cufe, numero ?? $"SETP{Random.Shared.Next(100_000_000, 999_999_999)}", fecha, comprador);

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

    /// <summary>"Foto" JPEG de un tiquete: fondo gris con ruido y el QR en una esquina, con margen variable.</summary>
    public static byte[] FotoConQr(string texto, int margen = 120, int ancho = 1200, int alto = 1600)
    {
        using var foto = Fondo(ancho, alto);
        using var qr = Qr(texto, 420);
        using (var lienzo = new SKCanvas(foto))
        {
            lienzo.DrawImage(SKImage.FromBitmap(qr), margen, alto - 420 - margen, new SKSamplingOptions(SKFilterMode.Nearest));
        }
        return Codificar(foto, SKEncodedImageFormat.Jpeg);
    }

    /// <summary>JPEG sin ningún QR (cada llamada es distinta).</summary>
    public static byte[] FotoSinQr(int ancho = 800, int alto = 600)
    {
        using var foto = Fondo(ancho, alto);
        // Bloques grandes al azar: cada foto es otro "documento" para el hash perceptual (A05). Sin
        // ellos, todas las fotos de prueba se parecen y A05 las junta entre pruebas (la base es compartida).
        using (var lienzo = new SKCanvas(foto))
        using (var pincel = new SKPaint())
        {
            for (var i = 0; i < 6; i++)
            {
                var gris = (byte)Random.Shared.Next(0, 200);
                pincel.Color = new SKColor(gris, gris, gris);
                lienzo.DrawRect(Random.Shared.Next(0, ancho - 150), Random.Shared.Next(0, alto - 120),
                    Random.Shared.Next(100, ancho / 2), Random.Shared.Next(80, alto / 2), pincel);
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

    private static SKBitmap Fondo(int ancho, int alto)
    {
        var bitmap = new SKBitmap(ancho, alto);
        using var lienzo = new SKCanvas(bitmap);
        lienzo.Clear(new SKColor(235, 235, 230));
        using var pincel = new SKPaint { Color = new SKColor(90, 90, 90), StrokeWidth = 3 };
        for (var i = 0; i < 40; i++)
        {
            lienzo.DrawLine(Random.Shared.Next(ancho), Random.Shared.Next(alto / 2), Random.Shared.Next(ancho), Random.Shared.Next(alto / 2), pincel);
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
