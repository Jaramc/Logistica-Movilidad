namespace LogisticaBackend.Configuration;

/// <summary>Topes de las imágenes que se abren, en millones de pixeles (ancho por alto). Sección "Imagenes".</summary>
public class ImagenesOptions
{
    public const string SectionName = "Imagenes";

    /// <summary>JPEG normal (secuencial), que se decodifica ya reducido. Por defecto caben las fotos de celulares de 108 megapixeles.</summary>
    public int MaxMegapixeles { get; set; } = 120;

    /// <summary>Formatos que no se reducen al decodificar (PNG, WebP…) y JPEG progresivos: cuestan más memoria.</summary>
    public int MaxMegapixelesSinEscalado { get; set; } = 40;
}
