namespace LogisticaBackend.Domain.Entities;

/// <summary>
/// Un viaje de un conductor con un vehículo. Solo puede haber un viaje Abierto o EnRevision por
/// conductor y otro por vehículo a la vez (índices únicos parciales en la configuración).
/// </summary>
public class Viaje
{
    public int Id { get; set; }

    public int ConductorId { get; set; }
    public Conductor? Conductor { get; set; }

    public int VehiculoId { get; set; }
    public Vehiculo? Vehiculo { get; set; }

    public string Origen { get; set; } = string.Empty;
    public string Destino { get; set; } = string.Empty;
    public string Cliente { get; set; } = string.Empty;
    public string? Manifiesto { get; set; }

    public decimal Flete { get; set; }

    /// <summary>Anticipo que el conductor declara en la app al abrir el viaje. Solo informativo: el saldo usa los traslados.</summary>
    public decimal? AnticipoDeclarado { get; set; }

    /// <summary>Id del elemento de la lista Viajes de SharePoint si el viaje se abrió desde la app. Único cuando no es nulo.</summary>
    public int? SpItemId { get; set; }

    /// <summary>Dónde se abrió: en el panel (la oficina) o desde la app del conductor.</summary>
    public CanalCreacionViaje CanalCreacion { get; set; } = CanalCreacionViaje.Panel;

    public DateOnly FechaInicio { get; set; }
    public DateOnly? FechaFin { get; set; }

    public EstadoViaje Estado { get; set; } = EstadoViaje.Abierto;

    /// <summary>Planilla para los viajes del panel; Soportes para los que llegan de la app (fase 3).</summary>
    public ModoLiquidacion ModoLiquidacion { get; set; } = ModoLiquidacion.Planilla;

    /// <summary>Semáforo de las alertas (fase 3). Lo recalcula el reevaluador; nunca se publica en SharePoint.</summary>
    public Semaforo Semaforo { get; set; } = Semaforo.Verde;

    /// <summary>Por qué un Administrador aprobó el viaje en rojo (fase 3). Null si no estaba en rojo.</summary>
    public string? JustificacionAprobacion { get; set; }

    /// <summary>
    /// El viaje se aprobó pero su expediente (fase 3, bloque 4) todavía no se generó: la tarea de
    /// reintentos lo genera. La aprobación nunca se revierte por esto.
    /// </summary>
    public bool ExpedientePendiente { get; set; }

    /// <summary>Saldo del viaje (= Σ gastos aceptados − anticipo). Null hasta que se aprueba.</summary>
    public decimal? SaldoViaje { get; set; }

    /// <summary>Usuario que abrió el viaje. Se toma de la sesión, nunca del cuerpo de la petición.</summary>
    public Guid? CreadoPorUsuarioId { get; set; }

    /// <summary>Usuario que aprobó el viaje. Se toma de la sesión, nunca del cuerpo de la petición.</summary>
    public Guid? AprobadoPorUsuarioId { get; set; }
    public DateTime? AprobadoEn { get; set; }

    /// <summary>Cuándo quedó Saldado (null si no lo está). La publicación omite los saldados hace más de 30 días.</summary>
    public DateTime? SaldadoEn { get; set; }

    /// <summary>
    /// Última modificación del viaje o de sus hijos (p. ej. un traslado). Tocarla al guardar un hijo
    /// obliga a reescribir la fila del viaje, así el xmin detecta el choque con una aprobación simultánea.
    /// </summary>
    public DateTime? ActualizadoEn { get; set; }

    /// <summary>Token de concurrencia optimista nativo de PostgreSQL (columna oculta de sistema xmin).</summary>
    public uint Version { get; set; }

    public ICollection<Traslado> Traslados { get; set; } = new List<Traslado>();
    public PlanillaViaje? Planilla { get; set; }
    public ICollection<JustificacionSinSoporte> Justificaciones { get; set; } = new List<JustificacionSinSoporte>();
}
