namespace LogisticaBackend.Interfaces;

/// <summary>Resultado de guardar un archivo en el almacén.</summary>
/// <param name="RutaRelativa">{codigoConductor}/{viajeId}/{sha256}.{ext}, con '/' como separador.</param>
/// <param name="YaExistia">true si el mismo contenido ya estaba guardado (no se volvió a escribir).</param>
public record ArchivoAlmacenado(string RutaRelativa, string Sha256, string ContentType, long TamanoBytes, bool YaExistia);

/// <summary>El contenido no es un JPEG, PNG, WebP, HEIC o PDF, está vacío o supera el tope.</summary>
public class ArchivoNoPermitidoException(string mensaje) : Exception(mensaje);

/// <summary>La imagen declara más megapixeles que el tope de su formato (sección Imagenes, H31). No se guarda ni se decodifica.</summary>
public sealed class ImagenDemasiadoGrandeException() : ArchivoNoPermitidoException("La imagen es demasiado grande.");

/// <summary>
/// Almacén de solo escritura de las fotos de soportes y planillas. Nunca sobrescribe ni borra: el
/// nombre del archivo es su SHA-256, así que el mismo contenido siempre cae en la misma ruta.
/// </summary>
public interface IAlmacenArchivos
{
    /// <summary>Valida el tipo por los bytes iniciales y el tamaño, calcula el SHA-256 y guarda.</summary>
    /// <exception cref="ArchivoNoPermitidoException">Tipo no permitido, vacío o demasiado grande.</exception>
    Task<ArchivoAlmacenado> GuardarAsync(string codigoConductor, int viajeId, Stream contenido, CancellationToken cancellationToken = default);

    /// <summary>Abre un archivo guardado. La ruta sale siempre de la base de datos, nunca del cliente.</summary>
    Stream Abrir(string rutaRelativa);
}
