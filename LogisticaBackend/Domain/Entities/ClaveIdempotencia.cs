namespace LogisticaBackend.Domain.Entities;

/// <summary>
/// Un envío ya registrado (H39). La fila se inserta en la misma transacción que la operación, con un
/// índice único por usuario y clave: si el mismo envío llega dos veces, la segunda recibe la respuesta
/// guardada y la operación no se repite. Solo se guardan los envíos que salieron bien. Se borran a los 7 días.
/// </summary>
public class ClaveIdempotencia
{
    public long Id { get; set; }

    /// <summary>Quien envió: la clave de un usuario no le sirve a otro.</summary>
    public Guid UsuarioId { get; set; }

    /// <summary>El UUID del encabezado Idempotency-Key.</summary>
    public Guid Clave { get; set; }

    /// <summary>Método y ruta ("POST /api/viajes/12/traslados").</summary>
    public string Ruta { get; set; } = string.Empty;

    /// <summary>SHA-256 (hex) del cuerpo tal como llegó.</summary>
    public string HashCuerpo { get; set; } = string.Empty;

    /// <summary>Código HTTP de la respuesta guardada.</summary>
    public int Estado { get; set; }

    /// <summary>Cuerpo JSON de la respuesta guardada.</summary>
    public string Respuesta { get; set; } = string.Empty;

    public DateTime CreadaEn { get; set; }
}
