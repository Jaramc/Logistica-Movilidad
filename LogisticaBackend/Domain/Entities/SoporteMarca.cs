namespace LogisticaBackend.Domain.Entities;

/// <summary>Señal que el lector deja en un soporte para que la administración lo mire. No bloquea nada.</summary>
public enum TipoMarcaSoporte
{
    /// <summary>Una foto con el mismo SHA-256 ya está en otro soporte.</summary>
    FotoRepetida,
    /// <summary>Otro soporte tiene el mismo CUFE.</summary>
    CufeRepetido,
    /// <summary>El valor del conductor y el leído difieren en más de la tolerancia ($1.000).</summary>
    ValorDistinto,
    /// <summary>La fecha de la factura cae fuera del viaje (con un día de tolerancia).</summary>
    FechaFueraDelViaje,
    /// <summary>Azure falló de forma transitoria hasta el tope de intentos: quedó sin lectura.</summary>
    LecturaFallida
}

/// <summary>
/// Marca de un soporte (bloque 6). Una por tipo y soporte. Las alertas completas con semáforo son
/// de la fase 3.
/// </summary>
public class SoporteMarca
{
    public long Id { get; set; }

    public int SoporteId { get; set; }
    public Soporte? Soporte { get; set; }

    public TipoMarcaSoporte Tipo { get; set; }

    /// <summary>Explicación corta para el panel, sin datos personales ("Misma foto que el soporte #12").</summary>
    public string Detalle { get; set; } = string.Empty;

    public DateTime CreadaEn { get; set; } = DateTime.UtcNow;
}
