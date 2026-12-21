namespace LogisticaBackend.DTOs;

/// <param name="ModoLiquidacion">Planilla (por defecto, como siempre) o Soportes: la oficina carga los soportes y el saldo sale de ellos.</param>
/// <param name="Anticipo">Anticipo inicial que la oficina entrega al abrir el viaje: queda como un traslado con la fecha de inicio.</param>
/// <param name="MedioAnticipo">Medio del anticipo: Transferencia (por defecto), Efectivo o Giro.</param>
public record AbrirViajeDto(int ConductorId, int VehiculoId, string Origen, string Destino, string Cliente, string? Manifiesto, decimal Flete, DateOnly FechaInicio,
    string? ModoLiquidacion = null, decimal? Anticipo = null, string? MedioAnticipo = null);

/// <summary>Medio: "Transferencia", "Efectivo" o "Giro".</summary>
public record RegistrarTrasladoDto(DateOnly Fecha, decimal Valor, string Medio, string? Nota);

public record ReabrirViajeDto(string? Motivo);

public record TrasladoDto(int Id, DateOnly Fecha, decimal Valor, string Medio, string? Nota, DateTime CreadoEn);

public record ViajeResumenDto(
    int Id, int ConductorId, string ConductorCodigo, string ConductorNombre, int VehiculoId, string Placa,
    string Origen, string Destino, string Cliente, decimal Flete, DateOnly FechaInicio, DateOnly? FechaFin,
    string Estado, decimal? SaldoViaje, DateTime? AprobadoEn,
    /// <summary>Verde, Amarillo o Rojo (fase 3).</summary>
    string Semaforo = "Verde",
    int AlertasAbiertas = 0
);

public record ViajeDetalleDto(
    int Id, int ConductorId, string ConductorCodigo, string ConductorNombre, int VehiculoId, string Placa,
    string Origen, string Destino, string Cliente, string? Manifiesto, decimal Flete,
    DateOnly FechaInicio, DateOnly? FechaFin, string Estado, decimal? SaldoViaje, decimal? Pendiente,
    decimal AnticipoTraslados, int? PlanillaId, List<TrasladoDto> Traslados,
    decimal? AnticipoDeclarado = null, bool DesdeApp = false,
    /// <summary>La planilla llegó de la app y nadie la ha revisado: hay que abrirla en el procesador antes de aprobar.</summary>
    bool PlanillaPendiente = false,
    /// <summary>Planilla o Soportes (fase 3).</summary>
    string ModoLiquidacion = "Planilla",
    string Semaforo = "Verde",
    int AlertasAbiertas = 0,
    /// <summary>Por qué se aprobó en rojo (solo Administrador).</summary>
    string? JustificacionAprobacion = null,
    /// <summary>Aprobado pero sin expediente todavía (se reintenta).</summary>
    bool ExpedientePendiente = false,
    /// <summary>Expedientes generados (uno por cada aprobación).</summary>
    int Expedientes = 0,
    /// <summary>
    /// H04: fechas de la planilla que impiden aprobar (con las fechas a corregir) y la diferencia con la
    /// fecha de fin que puso el conductor en la app. Solo mientras el viaje no está aprobado.
    /// </summary>
    List<string>? AvisosPlanilla = null,
    /// <summary>Panel (lo abrió la oficina) o AppConductor.</summary>
    string CanalCreacion = "Panel",
    /// <summary>Se puede pasar a liquidar con soportes: modo Planilla, abierto o en revisión y planilla sin revisar.</summary>
    bool PuedeLiquidarConSoportes = false
);

/// <summary>Pasa un viaje de modo Planilla a modo Soportes. El motivo queda en la auditoría.</summary>
public record LiquidarConSoportesDto(string? Motivo);

public record AprobarViajeRespuestaDto(ViajeDetalleDto Viaje, List<string>? Advertencias);

/// <summary>Filtros y paginación del listado de viajes. Tamaño máximo de página: 100.</summary>
public sealed class ConsultaViajesDto
{
    public const int TamanoMaximo = 100;

    public int Pagina { get; init; } = 1;
    public int Tamano { get; init; } = 20;
    public string? Estado { get; init; }
    /// <summary>Verde, Amarillo o Rojo (fase 3).</summary>
    public string? Semaforo { get; init; }
    public int? ConductorId { get; init; }
    public int? VehiculoId { get; init; }
    public string? Placa { get; init; }
    public DateOnly? Desde { get; init; }
    public DateOnly? Hasta { get; init; }
}
