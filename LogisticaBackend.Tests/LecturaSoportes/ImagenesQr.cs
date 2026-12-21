using System.Buffers.Binary;
using System.IO.Compression;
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
    /// <summary>Una foto con el QR guardada como WebP (como las que reenvía WhatsApp).</summary>
    public static byte[] WebpConQr(string texto)
    {
        using var bmp = SKBitmap.Decode(FotoConQr(texto));
        using var img = SKImage.FromBitmap(bmp);
        using var datos = img.Encode(SKEncodedImageFormat.Webp, 90);
        return datos.ToArray();
    }

    /// <summary>
    /// Un PDF escaneado de <paramref name="paginas"/> páginas con el QR solo en la página <paramref name="paginaConQr"/>
    /// (1 = la primera; 0 = en ninguna).
    /// </summary>
    public static byte[] PdfConQr(string texto, int paginas = 1, int paginaConQr = 1)
    {
        using var documento = new PdfSharp.Pdf.PdfDocument();
        for (var i = 1; i <= paginas; i++)
        {
            var pagina = documento.AddPage();
            pagina.Width = PdfSharp.Drawing.XUnit.FromPoint(595);
            pagina.Height = PdfSharp.Drawing.XUnit.FromPoint(842);
            using var g = PdfSharp.Drawing.XGraphics.FromPdfPage(pagina);
            g.DrawRectangle(PdfSharp.Drawing.XBrushes.White, 0, 0, 595, 842);
            if (i != paginaConQr) continue;
            using var flujo = new MemoryStream(Png(texto, 600));
            using var imagen = PdfSharp.Drawing.XImage.FromStream(flujo);
            g.DrawImage(imagen, 120, 200, 340, 340);
        }
        using var salida = new MemoryStream();
        documento.Save(salida);
        return salida.ToArray();
    }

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

    /// <summary>Foto grande con un QR que ocupa 1/<paramref name="divisor"/> del ancho. Rgb565: la mitad de memoria que a color completo.</summary>
    public static byte[] FotoGrandeConQr(string texto, int ancho, int alto, SKEncodedImageFormat formato, int divisor = 8)
    {
        using var foto = new SKBitmap(new SKImageInfo(ancho, alto, SKColorType.Rgb565, SKAlphaType.Opaque));
        using (var lienzo = new SKCanvas(foto))
        using (var pincel = new SKPaint { Color = new SKColor(90, 90, 90), StrokeWidth = ancho / 300f })
        using (var qr = Qr(texto, 400))
        using (var imagenQr = SKImage.FromBitmap(qr))
        {
            lienzo.Clear(new SKColor(235, 235, 230));
            var azar = Azar(texto);
            for (var i = 0; i < 40; i++)
                lienzo.DrawLine(azar.Next(ancho), azar.Next(alto / 2), azar.Next(ancho), azar.Next(alto / 2), pincel);
            var lado = ancho / (float)divisor;
            lienzo.DrawImage(imagenQr, SKRect.Create(lado / 2, alto - lado * 1.5f, lado, lado), new SKSamplingOptions(SKFilterMode.Nearest));
        }
        return Codificar(foto, formato);
    }

    /// <summary>PNG válido de 1 bit por pixel, todo negro: unos pocos KB para cientos de millones de pixeles (H31).</summary>
    public static byte[] PngEnorme(int ancho, int alto)
    {
        using var comprimido = new MemoryStream();
        using (var zlib = new ZLibStream(comprimido, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            var fila = new byte[(ancho + 7) / 8 + 1];
            for (var y = 0; y < alto; y++) zlib.Write(fila);
        }
        return ArmarPng(ancho, alto, comprimido.ToArray());
    }

    /// <summary>PNG que solo declara su tamaño: los datos no alcanzan para una fila.</summary>
    public static byte[] SoloEncabezadoPng(int ancho, int alto) => ArmarPng(ancho, alto, [0x78, 0x9C, 0x03, 0x00, 0x00, 0x00, 0x00, 0x01]);

    private static byte[] ArmarPng(int ancho, int alto, byte[] datos)
    {
        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, ancho);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), alto);
        ihdr[8] = 1; // 1 bit por pixel, escala de grises
        Trozo("IHDR", ihdr);
        Trozo("IDAT", datos);
        Trozo("IEND", []);
        return png.ToArray();

        void Trozo(string tipo, byte[] contenido)
        {
            byte[] cuerpo = [.. Encoding.ASCII.GetBytes(tipo), .. contenido];
            var numero = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(numero, contenido.Length);
            png.Write(numero);
            png.Write(cuerpo);
            BinaryPrimitives.WriteUInt32BigEndian(numero, Crc32(cuerpo));
            png.Write(numero);
        }
    }

    /// <summary>
    /// JPEG liso y válido (tres componentes sin submuestreo), escrito a mano: un bit por bloque y recorrido. Skia no
    /// escribe JPEG progresivos, que son los que más memoria piden al decodificarse.
    /// </summary>
    public static byte[] JpegLiso(int ancho, int alto, bool progresivo, bool porComponente = false)
    {
        using var jpeg = new MemoryStream();
        jpeg.Write([0xFF, 0xD8]);
        Segmento(0xDB, [0, .. Enumerable.Repeat((byte)1, 64)]);
        Segmento(progresivo ? (byte)0xC2 : (byte)0xC0,
            [8, (byte)(alto >> 8), (byte)alto, (byte)(ancho >> 8), (byte)ancho, 3, 1, 0x11, 0, 2, 0x11, 0, 3, 0x11, 0]);
        // Tablas de Huffman con un solo símbolo (0), de un bit: DC sin diferencia y fin de bloque.
        Segmento(0xC4, [0x00, 1, .. new byte[15], 0, 0x10, 1, .. new byte[15], 0]);
        var bloques = (long)((ancho + 7) / 8) * ((alto + 7) / 8);
        if (progresivo)
        {
            Recorrido([3, 1, 0, 2, 0, 3, 0, 0, 0, 0], bloques * 3);
            for (byte c = 1; c <= 3; c++) Recorrido([1, c, 0, 1, 63, 0], bloques);
        }
        else if (porComponente)
        {
            for (byte c = 1; c <= 3; c++) Recorrido([1, c, 0, 0, 63, 0], bloques * 2);
        }
        else
        {
            Recorrido([3, 1, 0, 2, 0, 3, 0, 0, 63, 0], bloques * 6);
        }
        jpeg.Write([0xFF, 0xD9]);
        return jpeg.ToArray();

        void Segmento(byte marca, byte[] datos)
        {
            jpeg.Write([0xFF, marca, (byte)((datos.Length + 2) >> 8), (byte)(datos.Length + 2)]);
            jpeg.Write(datos);
        }
        void Recorrido(byte[] encabezado, long bits)
        {
            Segmento(0xDA, encabezado);
            jpeg.Write(new byte[bits / 8]);
            if (bits % 8 != 0) jpeg.WriteByte((byte)(0xFF >> (int)(bits % 8))); // relleno con unos
        }
    }

    private static uint Crc32(byte[] datos)
    {
        var crc = uint.MaxValue;
        foreach (var b in datos)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        }
        return ~crc;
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
