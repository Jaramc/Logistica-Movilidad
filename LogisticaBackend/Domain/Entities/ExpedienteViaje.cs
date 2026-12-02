namespace LogisticaBackend.Domain.Entities;

/// <summary>
/// Expediente de un viaje aprobado en modo Soportes (fase 3, bloque 4): el JSON canónico con todo lo
/// que se aprobó, su SHA-256 y el PDF guardado en el almacén. Tabla de solo inserción (trigger):
/// reabrir y volver a aprobar genera uno nuevo (Numero + 1) y los anteriores se conservan.
/// </summary>
public class ExpedienteViaje
{
    public long Id { get; set; }

    public int ViajeId { get; set; }
    public Viaje? Viaje { get; set; }

    /// <summary>1 para la primera aprobación, 2 si se reabrió y se volvió a aprobar, etc.</summary>
    public int Numero { get; set; }

    /// <summary>JSON canónico, tal cual se calculó el hash (texto, no jsonb: jsonb reordena y cambia los bytes).</summary>
    public string Json { get; set; } = string.Empty;

    /// <summary>SHA-256 (hex) de los bytes UTF-8 de <see cref="Json"/>.</summary>
    public string Sha256Json { get; set; } = string.Empty;

    /// <summary>Ruta del PDF en el almacén ({codigoConductor}/{viajeId}/{sha256}.pdf). Nunca viene del cliente.</summary>
    public string RutaPdf { get; set; } = string.Empty;
    public string Sha256Pdf { get; set; } = string.Empty;
    public long TamanoPdf { get; set; }

    public DateTime GeneradoEn { get; set; }
}
