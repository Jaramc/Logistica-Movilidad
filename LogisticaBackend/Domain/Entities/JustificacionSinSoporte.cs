namespace LogisticaBackend.Domain.Entities;

/// <summary>
/// Valor que la administración reconoce en una categoría sin soporte (fase 3). Se puede anular,
/// nunca borrar (un trigger lo impide): la anulada queda en el historial y deja de contar.
/// </summary>
public class JustificacionSinSoporte
{
    public int Id { get; set; }

    public int ViajeId { get; set; }
    public Viaje? Viaje { get; set; }

    /// <summary>Una de las categorías canónicas de la planilla (ConceptoNormalizer).</summary>
    public string Categoria { get; set; } = string.Empty;

    public decimal Valor { get; set; }
    public string Texto { get; set; } = string.Empty;

    /// <summary>Usuario que la registró. Se toma de la sesión, nunca del cuerpo de la petición.</summary>
    public Guid? CreadaPorUsuarioId { get; set; }
    public DateTime CreadaEn { get; set; }

    public DateTime? AnuladaEn { get; set; }
    public Guid? AnuladaPorUsuarioId { get; set; }
    public string? MotivoAnulacion { get; set; }

    public bool Vigente => AnuladaEn is null;

    /// <summary>Token de concurrencia (xmin).</summary>
    public uint Version { get; set; }
}
