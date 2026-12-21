namespace LogisticaBackend.Configuration;

/// <summary>Lectura de soportes. Sección "Lectura".</summary>
public class LecturaOptions
{
    public const string SectionName = "Lectura";

    /// <summary>
    /// Leer también con Azure las facturas que traen QR, para comparar el QR con lo impreso (A08).
    /// Cada factura con QR cuesta una lectura de Azure más.
    /// </summary>
    public bool CompararQrConAzure { get; set; } = true;

    /// <summary>
    /// Lee los soportes recibidos por su cuenta, aunque la sincronización con SharePoint esté apagada (los que carga
    /// la oficina no pasan por SharePoint). Usa el mismo bloqueo que el ciclo de SharePoint: nunca leen los dos a la vez.
    /// </summary>
    public bool WorkerActivo { get; set; } = true;

    /// <summary>Cada cuánto busca soportes por leer.</summary>
    public TimeSpan Intervalo { get; set; } = TimeSpan.FromSeconds(30);
}
