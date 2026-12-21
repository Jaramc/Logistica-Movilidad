using System.Security.Cryptography;
using LogisticaBackend.Configuration;
using LogisticaBackend.Services.LecturaSoportes;
using Microsoft.Extensions.Options;

namespace LogisticaBackend.Services;

/// <summary>Un archivo ya leído y revisado. El nombre es solo para mostrar: en el almacén se guarda con su SHA-256.</summary>
public sealed record ArchivoRecibido(string Nombre, byte[] Bytes, TipoArchivo Tipo, string Sha256);

/// <summary>Por qué se rechazó el envío. Con <see cref="Campo"/>, es un error de validación (422) de ese campo.</summary>
public sealed record ProblemaArchivos(int Status, string Titulo, string Detalle, string? Campo = null);

/// <summary>Qué se acepta y con qué palabras se rechaza (la oficina trata de usted; al conductor, de tú).</summary>
public sealed record ReglasArchivos(
    string NombreCampo,
    int MaximoArchivos,
    IReadOnlySet<string> TiposPermitidos,
    string MensajeSinArchivos,
    string MensajeDemasiados,
    string MensajeVacio,
    string MensajeTipo,
    Func<long, string> MensajeTamano,
    string MensajeMegapixeles,
    IReadOnlyDictionary<string, string>? MensajesPorTipo = null);

/// <summary>
/// Recibe las fotos de un soporte, antes de tomar nada: tipo real (por los bytes, nunca por la extensión ni el
/// Content-Type del navegador), tamaño, megapixeles (H31, solo con el encabezado) y SHA-256. Lo usan la carga de la
/// oficina y la app web del conductor, así que los dos entran con las mismas reglas que la ingesta de SharePoint.
/// </summary>
public sealed class RecepcionArchivosSoporte(
    IOptions<ImagenesOptions> imagenes, IOptions<AlmacenOptions> almacen, AperturaImagenes aperturas, ILogger<RecepcionArchivosSoporte> log)
{
    public async Task<(List<ArchivoRecibido> Leidos, ProblemaArchivos? Problema)> LeerAsync(
        IReadOnlyList<IFormFile> archivos, ReglasArchivos reglas, CancellationToken ct)
    {
        if (archivos.Count == 0) return ([], new(StatusCodes.Status422UnprocessableEntity, "", reglas.MensajeSinArchivos, reglas.NombreCampo));
        if (archivos.Count > reglas.MaximoArchivos) return ([], new(StatusCodes.Status422UnprocessableEntity, "", reglas.MensajeDemasiados, reglas.NombreCampo));

        var tope = almacen.Value.TamanoMaximoBytes;
        var leidos = new List<ArchivoRecibido>();
        foreach (var archivo in archivos)
        {
            if (archivo.Length == 0) return ([], new(StatusCodes.Status422UnprocessableEntity, "", reglas.MensajeVacio, reglas.NombreCampo));
            if (archivo.Length > tope)
            {
                return ([], new(StatusCodes.Status413PayloadTooLarge, "Archivo demasiado grande", reglas.MensajeTamano(tope / (1024 * 1024))));
            }
            using var memoria = new MemoryStream((int)archivo.Length);
            await archivo.CopyToAsync(memoria, ct);
            var bytes = memoria.ToArray();

            var tipo = DetectorTipoArchivo.Detectar(bytes.AsSpan(0, Math.Min(bytes.Length, DetectorTipoArchivo.BytesNecesarios)));
            if (tipo is null || !reglas.TiposPermitidos.Contains(tipo.ContentType))
            {
                var mensaje = tipo is not null && reglas.MensajesPorTipo?.TryGetValue(tipo.ContentType, out var propio) == true
                    ? propio : reglas.MensajeTipo;
                return ([], new(StatusCodes.Status415UnsupportedMediaType, "Archivo no admitido", mensaje));
            }
            if (ImagenSegura.PasaDelTope(bytes, imagenes.Value))
            {
                return ([], new(StatusCodes.Status422UnprocessableEntity, "Imagen demasiado grande", reglas.MensajeMegapixeles));
            }
            var nombre = Texto(Path.GetFileName(archivo.FileName), 255) is { } n ? SinControles(n) : $"soporte.{tipo.Extension}";
            leidos.Add(new ArchivoRecibido(nombre, bytes, tipo, Convert.ToHexStringLower(SHA256.HashData(bytes))));
        }
        return (leidos, null);
    }

    /// <summary>
    /// Hash perceptual (A05) de las imágenes que SkiaSharp puede abrir, fuera de la transacción: abrir una foto no
    /// debe hacerse con el viaje tomado. Si no se puede, el soporte entra igual y el lector vuelve a intentarlo.
    /// </summary>
    public async Task<Dictionary<string, long>> HashesPerceptualesAsync(IEnumerable<ArchivoRecibido> archivos, CancellationToken ct)
    {
        var hashes = new Dictionary<string, long>();
        foreach (var a in archivos.Where(a => HashPerceptual.EsImagen(a.Tipo.ContentType)))
        {
            if (hashes.ContainsKey(a.Sha256)) continue;
            try
            {
                // El intento se cuenta antes de abrirla (H31), como en la ingesta.
                if (await aperturas.AbrirAsync(a.Sha256, () => Task.FromResult(HashPerceptual.Calcular(a.Bytes, imagenes.Value)), ct) is { } h)
                    hashes[a.Sha256] = h;
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
            {
                log.LogWarning(ex, "No se pudo calcular el hash perceptual de {Sha256}.", a.Sha256);
            }
        }
        return hashes;
    }

    private static string? Texto(string? texto, int maximo) =>
        string.IsNullOrWhiteSpace(texto) ? null : texto.Trim() is var t && t.Length > maximo ? t[..maximo] : texto.Trim();

    /// <summary>Sin caracteres de control en el nombre que se muestra.</summary>
    private static string SinControles(string nombre) => SharePoint.MapeoSharePoint.QuitarControles(nombre) is { Length: > 0 } limpio ? limpio : "soporte";
}
