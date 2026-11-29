namespace LogisticaBackend.Domain.Entities;

/// <summary>Tipo de soporte que el conductor elige en la app (opciones de la lista Soportes).</summary>
public enum TipoSoporte
{
    FacturaElectronica,
    TiquetePeaje,
    ReciboPOS,
    ReciboInformal
}

public enum EstadoSoporte
{
    /// <summary>Ingresado desde SharePoint, sin leer todavía.</summary>
    Recibido,
    /// <summary>Pasó por el lector (QR, Azure o, si es informal, sin lectura).</summary>
    Leido,
    Aceptado,
    Rechazado
}

/// <summary>De dónde salió la lectura del soporte.</summary>
public enum FuenteLectura
{
    Ninguna,
    QR,
    Azure
}

/// <summary>Tipo de reporte del conductor (opciones de la lista Reportes).</summary>
public enum TipoReporteConductor
{
    TrasladoFaltante,
    Otro
}

public enum EstadoReporteConductor
{
    Pendiente,
    Atendido
}
