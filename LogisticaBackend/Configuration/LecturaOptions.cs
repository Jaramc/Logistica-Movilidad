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
}
