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
    bool EditadoTrasAprobacion = false);

/// <param name="TotalAceptado">Σ valor aceptado de los soportes aceptados.</param>
/// <param name="TotalPlanilla">Total de gastos de la planilla del viaje, si ya tiene.</param>
/// <param name="FotosPlanilla">Fotos de la planilla enviadas desde la app.</param>
public record SoportesViajeDto(
    List<SoporteDto> Soportes,
    decimal TotalAceptado,
    decimal? TotalPlanilla,
    List<ArchivoSoporteDto> FotosPlanilla);

/// <param name="ValorAceptado">Si se omite, se acepta el valor leído.</param>
/// <param name="Justificacion">Obligatoria si el valor aceptado es distinto del leído.</param>
/// <param name="Version">xmin que el cliente leyó; si otra persona cambió el soporte, 409.</param>
/// <param name="Categoria">Opcional: corrige la categoría que eligió el conductor (una de las canónicas).</param>
public record AceptarSoporteDto(decimal? ValorAceptado, string? Justificacion, uint Version, string? Categoria = null);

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
