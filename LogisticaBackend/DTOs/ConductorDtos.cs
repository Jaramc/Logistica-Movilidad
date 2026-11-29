namespace LogisticaBackend.DTOs;

/// <summary>
/// Cédula y cuenta de Microsoft enmascaradas salvo para el rol Administrador (ver ConductoresController).
/// CuentaVinculada indica si hay un EntraObjectId; el id en sí no se expone.
/// </summary>
public record ConductorDto(
    int Id,
    string Codigo,
    string NombreCompleto,
    string Cedula,
    string? CuentaMicrosoft,
    bool CuentaVinculada,
    bool Activo,
    DateTime CreadoEn,
    decimal Saldo,
    bool TieneMovimientos,
    IReadOnlyList<PartidaPendienteDto> PartidasPendientes
);

/// <summary>Partida pendiente de la cuenta del conductor (ver CompensacionCuenta). Sirve de base para la alerta de antigüedad de la fase 3.</summary>
public record PartidaPendienteDto(long MovimientoOrigenId, int? ViajeId, decimal Pendiente, DateTime CreadoEn, int AntiguedadDias);

public record CrearConductorDto(string NombreCompleto, string Cedula);

public record ActualizarConductorDto(string NombreCompleto);

/// <summary>
/// Vincula el conductor con su cuenta de Microsoft 365. Los dos campos van juntos: ambos con valor
/// para vincular, o ambos nulos para quitar el vínculo.
/// </summary>
public record VincularCuentaMicrosoftDto(Guid? EntraObjectId, string? CuentaMicrosoft);

public record SaldoInicialDto(decimal Valor, DateOnly FechaCorte, string Justificacion);

/// <summary>Tipo: "DescuentoNomina" o "PagoEmpresa". El valor siempre es positivo; el servicio aplica el signo.</summary>
public record RegistrarPagoDto(int? ViajeId, string Tipo, decimal Valor, DateOnly Fecha, string? Quincena, string? Medio, string? Nota);

public record RegistrarAjusteDto(decimal Valor, string Justificacion);

public record MovimientoSaldoDto(
    long Id,
    string Tipo,
    decimal Valor,
    decimal SaldoResultante,
    DateOnly FechaCorte,
    string? Justificacion,
    int? ViajeId,
    int? PagoSaldoId,
    DateTime CreadoEn
);
