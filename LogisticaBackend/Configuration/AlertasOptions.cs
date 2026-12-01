namespace LogisticaBackend.Configuration;

/// <summary>Umbrales del motor de alertas (fase 3). Sección "Alertas".</summary>
public class AlertasOptions
{
    public const string SectionName = "Alertas";

    /// <summary>A01 pasa a roja si la diferencia de una categoría, o la suma de todas, pasa de este valor (COP).</summary>
    public decimal UmbralRojo { get; set; } = 50_000m;
}
