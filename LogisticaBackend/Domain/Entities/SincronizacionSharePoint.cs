namespace LogisticaBackend.Domain.Entities;

/// <summary>
/// Elemento de la lista Perfiles que creó el conductor. Ahí el backend le publica su saldo.
/// Si el conductor creó varios, vale el más antiguo.
/// </summary>
public class PerfilSharePoint
{
    public int Id { get; set; }

    public int ConductorId { get; set; }
    public Conductor? Conductor { get; set; }

    public int SpItemId { get; set; }
}

/// <summary>Estado de la sincronización de una lista de SharePoint (clave: nombre de la lista).</summary>
public class SyncEstado
{
    public string Lista { get; set; } = string.Empty;

    /// <summary>deltaLink de Graph para continuar desde el último cambio leído.</summary>
    public string? DeltaLink { get; set; }

    public DateTime? UltimaEjecucion { get; set; }
    public string? UltimoError { get; set; }
}

/// <summary>
/// Outbox: algo cambió lo que el conductor debe ver en SharePoint. Se encola en la misma
/// transacción que el cambio y el worker la marca publicada cuando SharePoint responde bien.
/// </summary>
public class PublicacionPendiente
{
    public long Id { get; set; }

    public int ConductorId { get; set; }
    public Conductor? Conductor { get; set; }

    public string Motivo { get; set; } = string.Empty;
    public DateTime CreadoEn { get; set; } = DateTime.UtcNow;
    public DateTime? PublicadoEn { get; set; }
}
