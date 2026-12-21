using PDFtoImage;
using SkiaSharp;

namespace LogisticaBackend.Services.LecturaSoportes;

/// <summary>
/// Convierte en imágenes las primeras páginas de un PDF escaneado (correspondencia) para buscar el QR de la
/// DIAN. Usa PDFtoImage (MIT) sobre PDFium (Apache-2.0/BSD-3). Azure lee el PDF directamente; esto solo sirve
/// para el QR.
/// </summary>
public static class RasterizadorPdf
{
    /// <summary>Páginas que se revisan como máximo: lo escaneado de un soporte cabe en pocas.</summary>
    public const int MaximoPaginas = 5;

    /// <summary>
    /// Las primeras <see cref="MaximoPaginas"/> páginas con el lado mayor de <paramref name="lado"/> pixeles
    /// (nunca más grandes: el tamaño se fija antes de dibujar, así una página enorme no llena la memoria).
    /// Se entregan una a una; quien las recorre debe liberarlas. Null si el PDF no se puede abrir (dañado o
    /// con contraseña).
    /// </summary>
    public static IEnumerable<SKBitmap>? Paginas(byte[] pdf, int lado)
    {
        // El servidor es Linux; en desarrollo, macOS o Windows. En otra plataforma no hay PDFium.
        if (!PlataformaConPdfium()) return null;
        int cantidad;
        try
        {
            cantidad = Conversion.GetPageCount(pdf);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
        return Recorrer(pdf, Math.Min(cantidad, MaximoPaginas), lado);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static IEnumerable<SKBitmap> Recorrer(byte[] pdf, int paginas, int lado)
    {
        for (var i = 0; i < paginas; i++)
        {
            SKBitmap? imagen;
            try
            {
                var tamano = Conversion.GetPageSize(pdf, i);
                if (tamano.Width <= 0 || tamano.Height <= 0) continue;
                var horizontal = tamano.Width >= tamano.Height;
                imagen = Conversion.ToImage(pdf, i, options: new RenderOptions
                {
                    Width = horizontal ? lado : null,
                    Height = horizontal ? null : lado,
                    WithAspectRatio = true,
                    WithAnnotations = false,
                    WithFormFill = false,
                    BackgroundColor = SKColors.White,
                });
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                continue; // una página que no se puede dibujar no impide revisar las demás
            }
            yield return imagen;
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatformGuard("linux")]
    [System.Runtime.Versioning.SupportedOSPlatformGuard("macos")]
    [System.Runtime.Versioning.SupportedOSPlatformGuard("windows")]
    private static bool PlataformaConPdfium() => OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() || OperatingSystem.IsWindows();
}
