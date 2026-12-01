namespace LogisticaBackend.Domain.Entities;

public enum NivelAlerta
{
    Amarilla,
    Roja
}

/// <summary>Semáforo del viaje, calculado de sus alertas (SemaforoViaje). Se guarda en el viaje para filtrar.</summary>
public enum Semaforo
{
    Verde,
    Amarillo,
    Rojo
}

public enum EstadoAlerta
{
    /// <summary>Sin decidir.</summary>
    Abierta,
    /// <summary>"Lo reviso y lo doy por bueno".</summary>
    Aceptada,
    /// <summary>"Es un problema real". No rechaza el soporte: eso es una acción aparte.</summary>
    Rechazada,
    /// <summary>La regla dejó de dispararse mientras estaba abierta.</summary>
    Resuelta
}

/// <summary>
/// Alerta antifraude de un viaje (fase 3). La crea y la mantiene el reevaluador a partir de
/// MotorAlertas; una persona la decide. Una por (viaje, clave): la clave identifica la instancia
/// ("A01:PARQUEO", "A06:soporte:12") y ValoresHash los valores que la dispararon, para saber si
/// una alerta decidida cambió y debe volver a abrirse. No se publica en SharePoint.
/// </summary>
public class AlertaViaje
{
    public long Id { get; set; }

    public int ViajeId { get; set; }
    public Viaje? Viaje { get; set; }

    public int? SoporteId { get; set; }
    public Soporte? Soporte { get; set; }

    /// <summary>A01 … A15.</summary>
    public string Codigo { get; set; } = string.Empty;

    public string Clave { get; set; } = string.Empty;
    public NivelAlerta Nivel { get; set; }

    /// <summary>Texto para la administración, sin datos personales.</summary>
    public string Detalle { get; set; } = string.Empty;

    /// <summary>SHA-256 (hex) del código, el nivel y los valores que la dispararon.</summary>
    public string ValoresHash { get; set; } = string.Empty;

    public EstadoAlerta Estado { get; set; } = EstadoAlerta.Abierta;

    public Guid? DecididaPor { get; set; }
    public DateTime? DecididaEn { get; set; }
    public string? Comentario { get; set; }

    public DateTime CreadaEn { get; set; }
    public DateTime ActualizadaEn { get; set; }

    /// <summary>Token de concurrencia (xmin).</summary>
    public uint Version { get; set; }
}
