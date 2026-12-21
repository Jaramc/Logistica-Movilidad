using System.Security.Cryptography;
using System.Text.RegularExpressions;
using LogisticaBackend.Configuration;
using LogisticaBackend.Interfaces;

namespace LogisticaBackend.Services;

/// <summary>
/// Almacén en disco: {Ruta}/{codigoConductor}/{viajeId}/{sha256}.{ext}. Crea los archivos con
/// FileMode.CreateNew, así que nunca sobrescribe; no expone ninguna operación de borrado.
/// </summary>
public sealed partial class AlmacenArchivosDisco : IAlmacenArchivos
{
    private readonly string _raiz;
    private readonly long _tamanoMaximo;
    private readonly ImagenesOptions? _topes;

    /// <param name="raiz">Ruta absoluta ya validada (ver AlmacenOptions.RutaEfectiva).</param>
    public AlmacenArchivosDisco(string raiz, long tamanoMaximoBytes, ImagenesOptions? topes = null)
    {
        _raiz = Path.GetFullPath(raiz);
        _tamanoMaximo = tamanoMaximoBytes;
        _topes = topes;
    }

    [GeneratedRegex("^[A-Z0-9]{1,10}$")]
    private static partial Regex CodigoValido();

    [GeneratedRegex("^[A-Z0-9]{1,10}/[0-9]{1,10}/[0-9a-f]{64}\\.(jpg|png|webp|heic|pdf)$")]
    private static partial Regex RutaValida();

    public async Task<ArchivoAlmacenado> GuardarAsync(string codigoConductor, int viajeId, Stream contenido, CancellationToken cancellationToken = default)
    {
        if (!CodigoValido().IsMatch(codigoConductor)) throw new ArgumentException("Código de conductor no válido.", nameof(codigoConductor));
        if (viajeId <= 0) throw new ArgumentOutOfRangeException(nameof(viajeId));

        // La lectura se corta en cuanto supera el tope, sin cargar el resto en memoria.
        var bytes = await LeerConTopeAsync(contenido, _tamanoMaximo, cancellationToken);
        if (bytes.Length == 0) throw new ArchivoNoPermitidoException("El archivo está vacío.");

        var tipo = DetectorTipoArchivo.Detectar(bytes.AsSpan(0, Math.Min(bytes.Length, DetectorTipoArchivo.BytesNecesarios)))
            ?? throw new ArchivoNoPermitidoException("El contenido no es un JPEG, PNG, WebP, HEIC o PDF.");
        if (ImagenSegura.PasaDelTope(bytes, _topes)) throw new ImagenDemasiadoGrandeException();

        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var relativa = $"{codigoConductor}/{viajeId}/{sha}.{tipo.Extension}";
        var absoluta = RutaAbsoluta(relativa);
        Directory.CreateDirectory(Path.GetDirectoryName(absoluta)!);

        try
        {
            await using var archivo = new FileStream(absoluta, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await archivo.WriteAsync(bytes, cancellationToken);
            await archivo.FlushAsync(cancellationToken);
            return new ArchivoAlmacenado(relativa, sha, tipo.ContentType, bytes.Length, YaExistia: false);
        }
        catch (IOException) when (File.Exists(absoluta))
        {
            // Mismo nombre = mismo SHA-256. Se verifica el contenido existente; si no coincide, el
            // almacén fue alterado y no se toca: que lo revise una persona.
            var existente = Convert.ToHexStringLower(await HashArchivoAsync(absoluta, cancellationToken));
            if (existente != sha)
            {
                throw new InvalidOperationException($"El archivo {relativa} del almacén no coincide con su SHA-256. No se sobrescribe.");
            }
            return new ArchivoAlmacenado(relativa, sha, tipo.ContentType, bytes.Length, YaExistia: true);
        }
    }

    public Stream Abrir(string rutaRelativa) =>
        new FileStream(RutaAbsoluta(rutaRelativa), FileMode.Open, FileAccess.Read, FileShare.Read);

    private string RutaAbsoluta(string relativa)
    {
        if (!RutaValida().IsMatch(relativa)) throw new ArgumentException("Ruta de almacén no válida.", nameof(relativa));
        var absoluta = Path.GetFullPath(Path.Combine(_raiz, relativa));
        if (!absoluta.StartsWith(_raiz.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new ArgumentException("Ruta de almacén no válida.", nameof(relativa));
        }
        return absoluta;
    }

    private static async Task<byte[]> LeerConTopeAsync(Stream contenido, long tope, CancellationToken ct)
    {
        using var memoria = new MemoryStream();
        var buffer = new byte[81920];
        int leidos;
        while ((leidos = await contenido.ReadAsync(buffer, ct)) > 0)
        {
            if (memoria.Length + leidos > tope)
            {
                throw new ArchivoNoPermitidoException($"El archivo supera el tope de {tope / (1024 * 1024)} MB.");
            }
            memoria.Write(buffer, 0, leidos);
        }
        return memoria.ToArray();
    }

    private static async Task<byte[]> HashArchivoAsync(string ruta, CancellationToken ct)
    {
        await using var archivo = new FileStream(ruta, FileMode.Open, FileAccess.Read, FileShare.Read);
        return await SHA256.HashDataAsync(archivo, ct);
    }
}
