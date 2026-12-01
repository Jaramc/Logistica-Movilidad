namespace LogisticaBackend.Domain.Entities;

/// <summary>Cómo se calcula el saldo de un viaje al aprobarlo.</summary>
public enum ModoLiquidacion
{
    /// <summary>Viajes abiertos desde el panel: el saldo sale de la planilla (TotalGastos − traslados), como en la fase 1.</summary>
    Planilla,

    /// <summary>
    /// Viajes que llegan de la app: el saldo lo calcula el sistema con los soportes aceptados, el
    /// porcentaje por regla y las justificaciones sin soporte. La planilla queda como "declarado".
    /// </summary>
    Soportes
}
