namespace LogisticaBackend.Domain.Entities;

/// <summary>
/// Soporte de gasto que el conductor sube desde la app (elemento de la lista Soportes de SharePoint) o que
/// la oficina carga en el panel con las fotos que le mandó el conductor (<see cref="Origen"/>).
/// La copia de lo que llegó la primera vez queda en <see cref="SnapshotOriginal"/> y nunca se
/// reemplaza: si el conductor edita el elemento después, se marca <see cref="EditadoDespuesDeEnviar"/>
/// y el snapshot sigue mandando.
/// </summary>
public class Soporte
{
    public int Id { get; set; }

    public int ViajeId { get; set; }
    public Viaje? Viaje { get; set; }

    /// <summary>Id del elemento en la lista Soportes. Único cuando no es nulo; null si lo cargó la oficina.</summary>
    public int? SpItemId { get; set; }

    public OrigenSoporte Origen { get; set; } = OrigenSoporte.AppConductor;

    /// <summary>Solo si lo cargó la oficina: cómo le llegó el soporte.</summary>
    public CanalRecepcion? CanalRecepcion { get; set; }

    /// <summary>Quién lo cargó en el panel (de la sesión, nunca del cuerpo). No puede aceptarlo.</summary>
    public Guid? CargadoPorUsuarioId { get; set; }
    public DateTime? CargadoEn { get; set; }

    /// <summary>Nota de la oficina sobre la carga, p. ej. "enviado por WhatsApp el 18/12 a las 4:10 p. m.".</summary>
    public string? NotaCarga { get; set; }

    /// <summary>
    /// Fecha aproximada del gasto que escribió la oficina. Las fotos de WhatsApp llegan sin EXIF, así que no
    /// hay hora de captura: esta fecha (o la de la factura) es la que se usa.
    /// </summary>
    public DateOnly? FechaAproximada { get; set; }

    /// <summary>
    /// La oficina lo borró antes de que se leyera. No se elimina (sus archivos son de solo inserción): queda
    /// rechazado, fuera de la bandeja, de las alertas y de los duplicados, y con el rastro en la auditoría.
    /// </summary>
    public DateTime? BorradoEn { get; set; }
    public Guid? BorradoPorUsuarioId { get; set; }

    // Lo que declara el conductor
    public TipoSoporte Tipo { get; set; }
    public decimal ValorConductor { get; set; }
    public string? CategoriaConductor { get; set; }
    public string? Nota { get; set; }
    public string? NombreVendedor { get; set; }
    public string? DocumentoVendedor { get; set; }
    public string? CelularVendedor { get; set; }

    /// <summary>Momento en que el conductor tomó la foto (lo envía la app).</summary>
    public DateTime? CapturadoEn { get; set; }

    /// <summary>Momento en que el backend lo ingresó por primera vez.</summary>
    public DateTime RecibidoEn { get; set; } = DateTime.UtcNow;

    public EstadoSoporte Estado { get; set; } = EstadoSoporte.Recibido;

    // Lo que leyó el sistema (bloque 6)
    public decimal? ValorLeido { get; set; }
    public string? NitProveedor { get; set; }
    public string? DvProveedor { get; set; }
    public string? NombreProveedor { get; set; }
    public string? Cufe { get; set; }
    public FuenteLectura FuenteLectura { get; set; } = FuenteLectura.Ninguna;

    /// <summary>Fecha de la factura o del tiquete, leída del QR o por Azure.</summary>
    public DateOnly? FechaFactura { get; set; }

    /// <summary>Número de la factura (NumFac del QR o InvoiceId de Azure).</summary>
    public string? NumeroFactura { get; set; }

    /// <summary>NIT o documento del comprador (DocAdq del QR o CustomerTaxId de Azure), sin DV. Para A07.</summary>
    public string? NitComprador { get; set; }

    // Lo impreso, leído por Azure en una factura que también trae QR (fase 3, A08). Null si no hubo lectura doble.
    public decimal? ValorImpreso { get; set; }
    public string? NitImpreso { get; set; }
    public DateOnly? FechaImpresa { get; set; }

    /// <summary>
    /// La factura se leyó por el QR pero no se pudo leer lo impreso con Azure: rechazo permanente o
    /// fallos transitorios hasta el tope de intentos. Deja la alerta A08 "sin comparar".
    /// </summary>
    public bool QrSinComparar { get; set; }

    /// <summary>Fallos transitorios al leerlo. Al llegar al tope pasa a Leido sin lectura con la marca LecturaFallida.</summary>
    public int IntentosLectura { get; set; }

    /// <summary>Entre 0 y 1. Null si no hubo lectura.</summary>
    public decimal? ConfianzaLectura { get; set; }

    // Revisión de la administración (bloque 8)
    public decimal? ValorAceptado { get; set; }

    /// <summary>
    /// Categoría que la administración corrigió al aceptar (fase 3). Null si dejó la del conductor,
    /// que nunca se sobrescribe. La conciliación usa esta si existe.
    /// </summary>
    public string? CategoriaCorregida { get; set; }

    /// <summary>Obligatoria si se acepta un valor distinto del leído.</summary>
    public string? JustificacionAceptacion { get; set; }
    public Guid? AceptadoPorUsuarioId { get; set; }
    public DateTime? AceptadoEn { get; set; }

    public string? MotivoRechazo { get; set; }
    public Guid? RechazadoPorUsuarioId { get; set; }
    public DateTime? RechazadoEn { get; set; }

    public bool EditadoDespuesDeEnviar { get; set; }

    /// <summary>
    /// El conductor lo editó cuando el viaje ya estaba aprobado o saldado: los archivos nuevos se
    /// guardaron solo como evidencia (no cambian valores ni saldo), con la alerta A15 y un aviso al conductor.
    /// </summary>
    public bool EditadoTrasAprobacion { get; set; }

    /// <summary>JSON (jsonb) con los campos y los SHA-256 de los adjuntos tal como llegaron la primera vez.</summary>
    public string SnapshotOriginal { get; set; } = "{}";

    /// <summary>
    /// SHA-256 de los campos de la app y los nombres de los adjuntos la última vez que se leyó el
    /// elemento. Si no cambió y el último cambio lo hizo la aplicación, es una escritura propia del
    /// backend y se ignora.
    /// </summary>
    public string? HuellaApp { get; set; }

    /// <summary>
    /// lastModifiedDateTime del elemento la última vez que se procesó. Si después hay una versión
    /// hecha por un usuario, el elemento se revisa aunque la última escritura sea del backend.
    /// </summary>
    public DateTime? UltimaModificacionVista { get; set; }

    /// <summary>Token de concurrencia (xmin).</summary>
    public uint Version { get; set; }

    public ICollection<SoporteArchivo> Archivos { get; set; } = new List<SoporteArchivo>();

}
