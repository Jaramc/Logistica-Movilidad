namespace LogisticaBackend.Domain.Entities;

/// <summary>
/// Archivo guardado en el almacén: una foto de un soporte, o la foto de la planilla de un viaje.
/// Exactamente uno de <see cref="SoporteId"/> y <see cref="ViajeId"/> tiene valor.
/// Tabla de SOLO inserción (trigger igual al de movimientos_saldo): si el conductor cambia una
/// foto, el archivo nuevo se agrega y el original se conserva.
/// </summary>
public class SoporteArchivo
{
    public long Id { get; set; }

    public int? SoporteId { get; set; }
    public Soporte? Soporte { get; set; }

    /// <summary>Solo para la foto de la planilla del viaje.</summary>
    public int? ViajeId { get; set; }
    public Viaje? Viaje { get; set; }

    /// <summary>Nombre del adjunto en SharePoint. Solo para mostrar; nunca se usa como ruta.</summary>
    public string NombreArchivo { get; set; } = string.Empty;

    /// <summary>Detectado por los bytes iniciales, no por la extensión.</summary>
    public string ContentType { get; set; } = string.Empty;

    public long TamanoBytes { get; set; }

    /// <summary>SHA-256 del contenido en hexadecimal minúscula (64 caracteres).</summary>
    public string Sha256 { get; set; } = string.Empty;

    /// <summary>Ruta relativa dentro del almacén: {codigoConductor}/{viajeId}/{sha256}.{ext}.</summary>
    public string RutaAlmacen { get; set; } = string.Empty;

    public DateTime RecibidoEn { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// dHash de 64 bits (fase 3, A05), calculado al recibir la foto JPEG o PNG. Null en otros tipos y
    /// en los archivos anteriores a la fase 3 (la tabla es de solo inserción: no se recalcula).
    /// </summary>
    public long? PHash { get; set; }
}
