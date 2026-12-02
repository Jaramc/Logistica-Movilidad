namespace LogisticaBackend.DTOs;

public record AlertaDto(
    long Id, int ViajeId, int? SoporteId, string Codigo, string Clave, string Nivel, string Detalle, string Estado,
    Guid? DecididaPor, string? DecididaPorNombre, DateTime? DecididaEn, string? Comentario, DateTime CreadaEn, DateTime ActualizadaEn, uint Version);

/// <summary>Alertas del viaje (vigentes y resueltas) y su semáforo.</summary>
public record AlertasViajeDto(int ViajeId, string Semaforo, int AlertasAbiertas, List<AlertaDto> Alertas);

/// <param name="Decision">Aceptar ("lo reviso y lo doy por bueno") o Rechazar ("es un problema real").</param>
/// <param name="Version">xmin que el cliente leyó; si otra persona cambió la alerta, 409.</param>
public record DecidirAlertaDto(string Decision, string Comentario, uint Version);

/// <param name="Justificacion">Obligatoria si el viaje (modo Soportes) está en rojo; solo un Administrador puede aprobarlo.</param>
public record AprobarViajeDto(string? Justificacion);
