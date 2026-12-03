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

/// <summary>
/// Lo último que el backend publicó en un elemento de SharePoint (clave: lista + SpItemId). Guarda
/// el hash de cada campo para escribir solo lo que cambió: cada escritura crea una versión en
/// SharePoint (límite 100) y no debe empujar fuera las versiones del conductor, que son la
/// evidencia. Va en tabla propia para no tocar el xmin de viajes, soportes y reportes.
/// </summary>
public class PublicacionElemento
{
    public string Lista { get; set; } = string.Empty;
    public int SpItemId { get; set; }

    /// <summary>SHA-256 de todos los campos publicados.</summary>
    public string Hash { get; set; } = string.Empty;

    /// <summary>JSON (jsonb) campo → SHA-256 del valor publicado. No guarda los valores.</summary>
    public string Campos { get; set; } = "{}";

    public DateTime ActualizadoEn { get; set; }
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
/// Última versión de un elemento de SharePoint (Viajes, Soportes, Reportes o Perfiles) que la
/// sincronización procesó. Un cambio solo se procesa si cada versión de usuario posterior la hizo
/// el creador del elemento; si alguna la hizo otro usuario, el elemento no avanza de aquí.
/// </summary>
public class VersionSharePointProcesada
{
    public string Lista { get; set; } = string.Empty;
    public int SpItemId { get; set; }

    /// <summary>Número de la versión (Graph las numera "1.0", "2.0"…).</summary>
    public decimal UltimaVersion { get; set; }

    public DateTime ActualizadoEn { get; set; }
}

/// <summary>Una versión de usuario que no hizo el creador del elemento.</summary>
public sealed record EdicionAjena(string Version, Guid EditadoPor, DateTimeOffset? EditadoEn);

/// <summary>
/// Un elemento de SharePoint detenido por una edición ajena. Mientras LiberadoEn sea null no se
/// procesa. Al liberarlo, las versiones hasta UltimaVersionAjena quedan revisadas y el siguiente
/// ciclo procesa el estado actual del elemento (ProcesadoEn). Las filas no se borran.
/// </summary>
public class ElementoDetenidoSharePoint
{
    public long Id { get; set; }
    public string Lista { get; set; } = string.Empty;
    public int SpItemId { get; set; }

    /// <summary>Id de objeto de Entra del dueño (createdBy).</summary>
    public Guid CreadoPor { get; set; }

    /// <summary>JSON (jsonb): lista de <see cref="EdicionAjena"/> sin revisar.</summary>
    public string Ediciones { get; set; } = "[]";

    public decimal UltimaVersionAjena { get; set; }
    public DateTime DetenidoEn { get; set; }

    public DateTime? LiberadoEn { get; set; }
    public Guid? LiberadoPorUsuarioId { get; set; }
    public string? ComentarioLiberacion { get; set; }

    /// <summary>Cuándo la sincronización procesó el elemento después de liberarlo.</summary>
    public DateTime? ProcesadoEn { get; set; }

    /// <summary>xmin.</summary>
    public uint Version { get; set; }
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
