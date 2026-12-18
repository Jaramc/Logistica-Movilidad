using FluentValidation;
using LogisticaBackend.Domain.Services;

namespace LogisticaBackend.Validators;

/// <summary>
/// Reglas que el servidor aplica aunque la interfaz ya las revise: el panel no es la única puerta
/// (la API se puede llamar directo). Cada una cierra un hallazgo de las pruebas de ataque.
/// </summary>
public static class ReglasComunes
{
    /// <summary>Fecha más antigua que se admite en un registro contable o en un filtro (H19, H21).</summary>
    public static readonly DateOnly FechaMinima = new(2000, 1, 1);

    /// <summary>Fecha más lejana que se admite en un filtro: evita desbordes al pasar a UTC (H19).</summary>
    public static readonly DateOnly FechaMaximaFiltro = new(2100, 12, 31);

    /// <summary>Página más alta de un listado: con más, el salto (página − 1) × tamaño se desborda (H19).</summary>
    public const int PaginaMaxima = 100_000;

    /// <summary>
    /// Monto en pesos mayor que 0, con máximo 2 decimales y hasta el tope. Un 0,001 ya no pasa "mayor que 0"
    /// para luego redondearse a 0,00 en la base (H17, H26).
    /// </summary>
    public static IRuleBuilderOptions<T, decimal> MontoPositivo<T>(this IRuleBuilder<T, decimal> regla, decimal tope)
    {
        var mensaje = $"El valor debe ser mayor que 0 y hasta {tope:N0}.";
        return regla
            .Must(v => decimal.Round(v, 2, MidpointRounding.AwayFromZero) > 0).WithMessage(mensaje)
            .LessThanOrEqualTo(tope).WithMessage(mensaje)
            .Must(TieneMaximoDosDecimales).WithMessage("El valor admite máximo 2 decimales.");
    }

    public static bool TieneMaximoDosDecimales(decimal valor) => decimal.Round(valor, 2) == valor;

    /// <summary>
    /// El texto es exactamente el nombre de un valor del enum. <c>Enum.TryParse</c> acepta "99", "-1" y
    /// "Transferencia,Efectivo"; esto no (H20).
    /// </summary>
    public static bool EsNombreDe<TEnum>(string? texto) where TEnum : struct, Enum =>
        texto is not null && Enum.GetNames<TEnum>().Contains(texto, StringComparer.Ordinal);

    /// <summary>Fecha contable entre <see cref="FechaMinima"/> y hoy (H21).</summary>
    public static IRuleBuilderOptions<T, DateOnly> FechaContable<T>(this IRuleBuilder<T, DateOnly> regla, TimeProvider reloj, string nombre) =>
        regla
            .GreaterThanOrEqualTo(FechaMinima).WithMessage($"{nombre} no puede ser anterior al {FechaMinima:dd/MM/yyyy}.")
            .Must(f => f <= FechaNegocio.Hoy(reloj)).WithMessage($"{nombre} no puede ser futura.");

    /// <summary>Filtro de fecha opcional dentro de un rango que la base y la conversión a UTC soportan (H19).</summary>
    public static IRuleBuilderOptions<T, DateOnly?> FechaDeFiltro<T>(this IRuleBuilder<T, DateOnly?> regla) =>
        regla.Must(f => f is null || (f >= FechaMinima && f <= FechaMaximaFiltro))
            .WithMessage($"La fecha debe estar entre el {FechaMinima:dd/MM/yyyy} y el {FechaMaximaFiltro:dd/MM/yyyy}.");

    public static IRuleBuilderOptions<T, int> PaginaValida<T>(this IRuleBuilder<T, int> regla) =>
        regla.InclusiveBetween(1, PaginaMaxima).WithMessage($"La página debe estar entre 1 y {PaginaMaxima:N0}.");

    /// <summary>Texto obligatorio que se ve: no vale uno hecho solo de espacios invisibles (H28).</summary>
    public static IRuleBuilderOptions<T, string> TextoVisibleObligatorio<T>(this IRuleBuilder<T, string> regla, string mensaje) =>
        regla.Must(TextoVisible.TieneContenido).WithMessage(mensaje);
}
