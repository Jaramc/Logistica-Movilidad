namespace LogisticaBackend.Configuration;

/// <summary>Almacén de las fotos de soportes y planillas que llegan de SharePoint. Sección "Almacen".</summary>
public class AlmacenOptions
{
    public const string SectionName = "Almacen";

    /// <summary>
    /// Carpeta raíz. En Docker debe ser un volumen persistente incluido en los backups.
    /// Si está vacía (solo fuera de Production) se usa <see cref="RutaPorDefecto"/>, fuera del repositorio.
    /// </summary>
    public string? Ruta { get; set; }

    /// <summary>Tope por archivo.</summary>
    public long TamanoMaximoBytes { get; set; } = 15 * 1024 * 1024;

    public static string RutaPorDefecto() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
        "LogisticaMovilidad", "almacen");

    /// <summary>Ruta absoluta efectiva. Falla si queda dentro de la carpeta de la aplicación (y por tanto del repo).</summary>
    public string RutaEfectiva(IHostEnvironment entorno)
    {
        if (string.IsNullOrWhiteSpace(Ruta) && entorno.IsProduction())
        {
            throw new InvalidOperationException(
                "Falta Almacen:Ruta. En producción debe apuntar a un volumen persistente incluido en los backups.");
        }

        var ruta = Path.GetFullPath(string.IsNullOrWhiteSpace(Ruta) ? RutaPorDefecto() : Ruta);
        var raizApp = Path.GetFullPath(entorno.ContentRootPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if ((ruta + Path.DirectorySeparatorChar).StartsWith(raizApp, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Almacen:Ruta no puede quedar dentro de la carpeta de la aplicación.");
        }
        return ruta;
    }
}
