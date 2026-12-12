namespace LogisticaBackend.DTOs;

public sealed record RegistroAuditoriaDto(
    long Id,
    DateTime FechaUtc,
    Guid? UsuarioId,
    string? UsuarioEmail,
    string Accion,
    string? Entidad,
    string? EntidadId,
    string? Ip,
    string? Detalle,
    bool Exito,
    string? UsuarioNombre,
    string? UsuarioFoto);

public sealed class ConsultaAuditoriaDto
{
    public int Pagina { get; init; } = 1;
    public int Tamano { get; init; } = 50;
    public DateOnly? Desde { get; init; }
    public DateOnly? Hasta { get; init; }
    public string? Accion { get; init; }
    /// <summary>Con EntidadId: todo lo auditado de un elemento (p. ej. Entidad=Viajes, EntidadId=12).</summary>
    public string? Entidad { get; init; }
    public string? EntidadId { get; init; }
    public Guid? UsuarioId { get; init; }
}
