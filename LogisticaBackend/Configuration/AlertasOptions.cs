namespace LogisticaBackend.Configuration;

/// <summary>Umbrales del motor de alertas (fase 3). Sección "Alertas".</summary>
public class AlertasOptions
{
    public const string SectionName = "Alertas";

    /// <summary>A01 pasa a roja si la diferencia de una categoría, o la suma de todas, pasa de este valor (COP).</summary>
    public decimal UmbralRojo { get; set; } = 50_000m;

    /// <summary>A05: dos fotos son casi idénticas si su dHash difiere en este número de bits o menos.</summary>
    public int DistanciaPHash { get; set; } = 6;

    /// <summary>A13: días desde el cierre del viaje sin que su partida quede en 0 por pagos o descuentos de nómina.</summary>
    public int DiasPlazoPago { get; set; } = 30;

    /// <summary>Corre la tarea diaria que reevalúa los viajes aprobados (A13). Las pruebas la apagan.</summary>
    public bool TareaDiariaActiva { get; set; } = true;
}
