namespace LogisticaBackend.DTOs;

public record CategoriaConciliacionDto(
    string Categoria, decimal Declarado, decimal Soportado, decimal PorRegla, decimal Diferencia, decimal Justificado, decimal PorJustificar);

public record JustificacionSinSoporteDto(
    int Id, string Categoria, decimal Valor, string Texto, Guid? CreadaPorUsuarioId, DateTime CreadaEn,
    bool Vigente, DateTime? AnuladaEn, Guid? AnuladaPorUsuarioId, string? MotivoAnulacion);

/// <summary>Conciliación del viaje. Positivo = la empresa le debe al conductor.</summary>
public record ConciliacionViajeDto(
    int ViajeId,
    string ModoLiquidacion,
    List<CategoriaConciliacionDto> Categorias,
    decimal TotalDeclarado,
    decimal TotalSoportado,
    decimal Porcentaje,
    decimal TotalJustificado,
    decimal Calculado,
    decimal TotalTraslados,
    decimal SaldoViajeCalculado,
    decimal? TotalGastosEscrito,
    decimal? SaldoNuevoDeclarado,
    List<JustificacionSinSoporteDto> Justificaciones);

public record RegistrarJustificacionDto(string Categoria, decimal Valor, string Texto);

public record AnularJustificacionDto(string Motivo);
