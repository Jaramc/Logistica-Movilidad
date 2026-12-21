namespace LogisticaBackend.Domain.Entities;

/// <summary>Reporte que el conductor envía desde la app (lista Reportes), por ejemplo un traslado que no le llegó.</summary>
public class ReporteConductor
{
    public int Id { get; set; }

    public int ConductorId { get; set; }
    public Conductor? Conductor { get; set; }

    public int? ViajeId { get; set; }
    public Viaje? Viaje { get; set; }

    /// <summary>Id del elemento en la lista Reportes. Único.</summary>
    public int? SpItemId { get; set; }

    public TipoReporteConductor Tipo { get; set; }
    public decimal? Valor { get; set; }
    public DateOnly? Fecha { get; set; }
    public string? Nota { get; set; }

    public EstadoReporteConductor Estado { get; set; } = EstadoReporteConductor.Pendiente;
    public string? Respuesta { get; set; }
    public Guid? AtendidoPorUsuarioId { get; set; }
    public DateTime? AtendidoEn { get; set; }

    public DateTime CreadoEn { get; set; } = DateTime.UtcNow;

    /// <summary>Token de concurrencia (xmin).</summary>
    public uint Version { get; set; }
}
