namespace LogisticaBackend.DTOs;

/// <param name="Url">Ruta relativa del endpoint que sirve el archivo (nunca la ruta del almacén).</param>
/// <param name="Original">true si llegó con el soporte (está en el snapshot); false si se agregó después de una edición.</param>
public record ArchivoSoporteDto(long Id, string NombreArchivo, string ContentType, long TamanoBytes, string Url, bool Original);

/// <summary>Alerta vigente de un soporte (fase 3): Tipo es el código de la alerta (A04, A16…).</summary>
public record MarcaSoporteDto(string Tipo, string Detalle);

public record SoporteDto(
    int Id,
    int ViajeId,
    string Tipo,
    decimal ValorConductor,
    string? CategoriaConductor,
    string? Nota,
    string? NombreVendedor,
    string? DocumentoVendedor,
    string? CelularVendedor,
    DateTime? CapturadoEn,
    DateTime RecibidoEn,
    string Estado,
    decimal? ValorLeido,
    string? NitProveedor,
    string? DvProveedor,
    string? NombreProveedor,
    string? Cufe,
    DateOnly? FechaFactura,
    string? NumeroFactura,
    string FuenteLectura,
    decimal? ConfianzaLectura,
    decimal? ValorAceptado,
    string? JustificacionAceptacion,
    string? AceptadoPor,
    DateTime? AceptadoEn,
    string? MotivoRechazo,
    string? RechazadoPor,
    DateTime? RechazadoEn,
    bool EditadoDespuesDeEnviar,
    uint Version,
    List<ArchivoSoporteDto> Archivos,
    List<MarcaSoporteDto> Marcas,
    /// <summary>Categoría corregida al aceptar (fase 3). Null si vale la del conductor.</summary>
    string? CategoriaCorregida = null,
    /// <summary>Editado con el viaje ya aprobado: los archivos nuevos son solo evidencia.</summary>
    bool EditadoTrasAprobacion = false,
    /// <summary>AppConductor o CargadoPorOficina.</summary>
    string Origen = "AppConductor",
    /// <summary>WhatsApp, Correspondencia, Correo u Otro (solo si lo cargó la oficina).</summary>
    string? CanalRecepcion = null,
    string? CargadoPor = null,
    DateTime? CargadoEn = null,
    string? NotaCarga = null,
    DateOnly? FechaAproximada = null,
    /// <summary>Lo cargó quien está consultando: no puede aceptarlo (separación de funciones).</summary>
    bool CargadoPorUsted = false,
    /// <summary>Quien consulta puede corregir sus datos o borrarlo: sigue sin leer y lo cargó él (o es Administrador).</summary>
    bool PuedeCorregirCarga = false,
    /// <summary>Por dónde llegó: App (la app web del conductor), Oficina (cargado por la oficina) o SharePoint (la app antigua).</summary>
    string Canal = "SharePoint");

/// <param name="TotalAceptado">Σ valor aceptado de los soportes aceptados.</param>
/// <param name="TotalPlanilla">Total de gastos de la planilla del viaje, si ya tiene.</param>
/// <param name="FotosPlanilla">Fotos de la planilla enviadas desde la app.</param>
public record SoportesViajeDto(
    List<SoporteDto> Soportes,
    decimal TotalAceptado,
    decimal? TotalPlanilla,
    List<ArchivoSoporteDto> FotosPlanilla,
    /// <summary>Seguridad:PermitirAprobarLoCargado: quien cargó un soporte puede aceptarlo con una justificación.</summary>
    bool PermitirAprobarLoCargado = false);

/// <param name="ValorAceptado">Si se omite, se acepta el valor leído.</param>
/// <param name="Justificacion">Obligatoria si el valor aceptado es distinto del leído.</param>
/// <param name="Version">xmin que el cliente leyó; si otra persona cambió el soporte, 409.</param>
/// <param name="Categoria">Opcional: corrige la categoría que eligió el conductor (una de las canónicas).</param>
/// <param name="JustificacionCargaPropia">
/// Solo si Seguridad:PermitirAprobarLoCargado está activa y quien acepta es quien cargó el soporte: por qué lo
/// acepta él mismo. Queda en la auditoría.
/// </param>
public record AceptarSoporteDto(decimal? ValorAceptado, string? Justificacion, uint Version, string? Categoria = null, string? JustificacionCargaPropia = null);

/// <summary>Datos que la oficina escribe al cargar un soporte (el formulario multipart, sin los archivos).</summary>
public sealed class CargaSoporteForm : IDatosCargaSoporte
{
    public string? Tipo { get; init; }
    public string? Categoria { get; init; }
    /// <summary>Lo que dijo el conductor por WhatsApp o lo que anotó en la planilla.</summary>
    public decimal? ValorDeclarado { get; init; }
    public DateOnly? FechaAproximada { get; init; }
    public string? Canal { get; init; }
    public string? Nota { get; init; }
    public string? NombreVendedor { get; init; }
    public string? DocumentoVendedor { get; init; }
    public string? CelularVendedor { get; init; }
}

/// <summary>Corrige lo que escribió la oficina mientras el soporte sigue sin leer.</summary>
public record EditarCargaSoporteDto(string? Tipo, string? Categoria, decimal? ValorDeclarado, DateOnly? FechaAproximada, string? Canal,
    string? Nota, string? NombreVendedor, string? DocumentoVendedor, string? CelularVendedor, uint Version) : IDatosCargaSoporte;

/// <summary>Lo que escribe la oficina de un soporte, al cargarlo o al corregirlo (mismas reglas).</summary>
public interface IDatosCargaSoporte
{
    string? Tipo { get; }
    string? Categoria { get; }
    decimal? ValorDeclarado { get; }
    DateOnly? FechaAproximada { get; }
    string? Canal { get; }
    string? Nota { get; }
    string? NombreVendedor { get; }
    string? DocumentoVendedor { get; }
    string? CelularVendedor { get; }
}

public record BorrarSoporteDto(string? Motivo, uint Version);

public record RechazarSoporteDto(string Motivo, uint Version);

public record ReporteConductorDto(
    int Id,
    int ConductorId,
    string ConductorCodigo,
    string ConductorNombre,
    int? ViajeId,
    string Tipo,
    decimal? Valor,
    DateOnly? Fecha,
    string? Nota,
    string Estado,
    string? Respuesta,
    string? AtendidoPor,
    DateTime? AtendidoEn,
    DateTime CreadoEn,
    uint Version);

public record ResponderReporteDto(string Respuesta, uint Version);

public record EstadoListaSharePointDto(string Lista, DateTime? UltimaEjecucion, string? UltimoError);

/// <param name="Modo">Real, Falso o Deshabilitado.</param>
/// <param name="Mensaje">Texto para el encabezado cuando la sincronización está deshabilitada.</param>
public record EstadoSincronizacionDto(string Modo, string? Mensaje, DateTime? UltimaEjecucion, string? UltimoError,
    int PublicacionesPendientes, List<EstadoListaSharePointDto> Listas);
