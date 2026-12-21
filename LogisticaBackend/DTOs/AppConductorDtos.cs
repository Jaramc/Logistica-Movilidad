namespace LogisticaBackend.DTOs;

// ------------------------------------------------------------------ Acceso (panel, Administrador)

/// <param name="Codigo">Código temporal de primer ingreso. Se muestra solo en esta respuesta: no se guarda en claro.</param>
public record AccesoConductorCreadoDto(int ConductorId, string Cedula, string Codigo, DateTime VenceEn, bool Restablecido);

// ------------------------------------------------------------------ Sesión del conductor

public record IngresarConductorDto(string? Cedula, string? Clave);

/// <param name="ClaveActual">Solo si ya tiene clave propia; con el código temporal no se pide.</param>
public record CambiarClaveConductorDto(string? ClaveActual, string? ClaveNueva);

public record SesionConductorDto(string Nombre, string Codigo, bool RequiereCambioClave, bool RequiereConsentimiento);

public record ConsentimientoConductorDto(string Version, string Texto, bool Aceptado, DateTime? AceptadoEn);

public record AceptarConsentimientoDto(string? Version);

// ------------------------------------------------------------------ API del conductor

public record PerfilConductorDto(string Nombre, string Codigo, decimal Saldo, string SaldoTexto,
    bool ConsentimientoAceptado, string? VersionConsentimiento, DateTime? ConsentimientoAceptadoEn);

public record VehiculoConductorDto(string Placa, string Tipo);

public record ViajeConductorResumenDto(int Id, string Placa, string Origen, string Destino, string Cliente,
    DateOnly FechaInicio, DateOnly? FechaFin, string Estado, decimal Flete, decimal? Anticipo,
    int Soportes, decimal TotalDeclarado, decimal TotalAceptado, bool AbiertoPorLaOficina);

/// <param name="Estado">Como lo ve el conductor: Recibido, EnRevision, Aprobado o Rechazado.</param>
/// <param name="Canal">App, Oficina o SharePoint.</param>
public record SoporteConductorDto(int Id, string Tipo, string? Categoria, decimal ValorDeclarado, decimal? ValorAceptado,
    string Estado, string? Motivo, string? Proveedor, DateTime RecibidoEn, string Canal);

public record ViajeConductorDetalleDto(int Id, string Placa, string Origen, string Destino, string Cliente, string? Manifiesto,
    DateOnly FechaInicio, DateOnly? FechaFin, string Estado, decimal Flete, decimal? Anticipo, bool AbiertoPorLaOficina,
    string Mensaje, IReadOnlyList<string> Traslados, IReadOnlyList<SoporteConductorDto> Soportes,
    bool PuedeAgregarSoportes, bool PuedeCerrar, bool TieneLiquidacion);

/// <summary>Sin conductor: sale de la sesión. Si alguien lo manda en el cuerpo, se ignora.</summary>
public record AbrirViajeConductorDto(string? Placa, string? Origen, string? Destino, string? Cliente,
    decimal? Flete, decimal? Anticipo, string? Manifiesto);

/// <summary>Campos del formulario multipart de un gasto. Las fotos van aparte, en <c>fotos</c>.</summary>
public class SoporteConductorForm
{
    public string? Tipo { get; set; }
    public string? Categoria { get; set; }
    public decimal? Valor { get; set; }
    public string? NombreVendedor { get; set; }
    public string? DocumentoVendedor { get; set; }
    public string? CelularVendedor { get; set; }
    public string? Nota { get; set; }
}

public record CerrarViajeConductorDto(DateOnly? FechaFin);

public record CrearReporteConductorDto(string? Tipo, int? ViajeId, decimal? Valor, DateOnly? Fecha, string? Nota);

public record ReporteConductorAppDto(int Id, string Tipo, int? ViajeId, decimal? Valor, DateOnly? Fecha, string? Nota,
    string Estado, string? Respuesta, DateTime CreadoEn);
