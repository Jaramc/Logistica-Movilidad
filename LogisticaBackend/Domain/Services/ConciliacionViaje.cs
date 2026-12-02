namespace LogisticaBackend.Domain.Services;

/// <summary>Cómo se lleva el porcentaje a la centena.</summary>
public enum RedondeoPorcentaje
{
    /// <summary>Hacia abajo, como en la planilla real (697.680 → 697.600).</summary>
    Abajo,

    /// <summary>A la centena más cercana; la mitad sube (697.650 → 697.700).</summary>
    Cercano
}

/// <summary>Un renglón de gasto escrito en la planilla.</summary>
public sealed record RenglonDeclarado(string Categoria, decimal Valor);

/// <summary>Un soporte aceptado por la administración, con el valor que se le reconoció.</summary>
public sealed record SoporteConciliado(string Categoria, decimal ValorAceptado);

/// <summary>Una justificación sin soporte vigente (las anuladas no entran).</summary>
public sealed record JustificacionConciliada(string Categoria, decimal Valor);

/// <summary>Todo lo que necesita la conciliación de un viaje. No toca la base de datos.</summary>
public sealed record EntradaConciliacion(
    IReadOnlyList<RenglonDeclarado> Renglones,
    IReadOnlyList<SoporteConciliado> Soportes,
    IReadOnlyList<JustificacionConciliada> Justificaciones,
    IReadOnlyList<decimal> Traslados,
    decimal Flete,
    decimal PorcentajeFlete,
    RedondeoPorcentaje RedondeoPorcentaje,
    /// <summary>Total de gastos escrito en la planilla. Null si no hay planilla.</summary>
    decimal? TotalGastosEscrito = null,
    /// <summary>Saldo nuevo escrito en la planilla. Null si no se escribió.</summary>
    decimal? SaldoNuevoDeclarado = null);

/// <summary>
/// Una categoría de la conciliación. Diferencia = declarado − (soportado + por regla).
/// PorJustificar = lo que la diferencia deja sin cubrir después de las justificaciones (nunca negativo):
/// es el tope de una justificación nueva en la categoría.
/// </summary>
public sealed record CategoriaConciliada(
    string Categoria,
    decimal Declarado,
    decimal Soportado,
    decimal PorRegla,
    decimal Diferencia,
    decimal Justificado,
    decimal PorJustificar);

/// <summary>Resultado de la conciliación. Convención de signo: positivo = la empresa le debe al conductor.</summary>
public sealed record ResultadoConciliacion(
    IReadOnlyList<CategoriaConciliada> Categorias,
    decimal TotalDeclarado,
    decimal TotalSoportado,
    decimal Porcentaje,
    decimal TotalJustificado,
    /// <summary>Σ soportes aceptados + porcentaje por regla + Σ justificado sin soporte.</summary>
    decimal Calculado,
    decimal TotalTraslados,
    /// <summary>Calculado − Σ traslados.</summary>
    decimal SaldoViajeCalculado,
    decimal? TotalGastosEscrito,
    decimal? SaldoNuevoDeclarado);

/// <summary>
/// Conciliación de un viaje en modo Soportes (fase 3): "el soporte manda, la planilla se compara".
/// Función pura: misma entrada, mismo resultado.
/// </summary>
public static class ConciliacionViaje
{
    /// <summary>Porcentaje del flete por regla, llevado a la centena. No necesita soporte.</summary>
    public static decimal PorcentajePorRegla(decimal flete, decimal porcentajeFlete, RedondeoPorcentaje redondeo)
    {
        var centenas = flete * porcentajeFlete / 100m;
        return redondeo switch
        {
            RedondeoPorcentaje.Cercano => decimal.Round(centenas, 0, MidpointRounding.AwayFromZero),
            _ => decimal.Floor(centenas),
        } * 100m;
    }

    public static ResultadoConciliacion Calcular(EntradaConciliacion entrada)
    {
        ArgumentNullException.ThrowIfNull(entrada);

        var porcentaje = PorcentajePorRegla(entrada.Flete, entrada.PorcentajeFlete, entrada.RedondeoPorcentaje);

        var declarado = Sumar(entrada.Renglones.Select(r => (r.Categoria, r.Valor)));
        var soportado = Sumar(entrada.Soportes.Select(s => (s.Categoria, s.ValorAceptado)));
        var justificado = Sumar(entrada.Justificaciones.Select(j => (j.Categoria, j.Valor)));

        var categorias = declarado.Keys.Concat(soportado.Keys).Concat(justificado.Keys)
            .Append(ConceptoNormalizer.Porcentaje)
            .Distinct()
            .Select(c =>
            {
                var d = declarado.GetValueOrDefault(c);
                var s = soportado.GetValueOrDefault(c);
                var regla = c == ConceptoNormalizer.Porcentaje ? porcentaje : 0m;
                var j = justificado.GetValueOrDefault(c);
                var diferencia = d - s - regla;
                return new CategoriaConciliada(c, d, s, regla, diferencia, j, Math.Max(0m, diferencia - j));
            })
            // PORCENTAJE solo aparece si tiene algo: un viaje sin flete ni renglón no lo muestra.
            .Where(c => c.Declarado != 0m || c.Soportado != 0m || c.PorRegla != 0m || c.Justificado != 0m)
            .OrderBy(c => Orden(c.Categoria))
            .ToList();

        var totalSoportado = soportado.Values.Sum();
        var totalJustificado = justificado.Values.Sum();
        var calculado = CalculadoraLiquidacion.Redondear(totalSoportado + porcentaje + totalJustificado);
        var traslados = CalculadoraLiquidacion.Redondear(entrada.Traslados.Sum(CalculadoraLiquidacion.Redondear));

        return new ResultadoConciliacion(
            categorias,
            declarado.Values.Sum(),
            totalSoportado,
            porcentaje,
            totalJustificado,
            calculado,
            traslados,
            CalculadoraLiquidacion.Redondear(calculado - traslados),
            entrada.TotalGastosEscrito,
            entrada.SaldoNuevoDeclarado);
    }

    /// <summary>Categoría canónica de un texto libre (la del soporte la escribe la app; puede venir vacía o en minúsculas).</summary>
    public static string Categoria(string? texto) => ConceptoNormalizer.Normalizar(texto);

    private static Dictionary<string, decimal> Sumar(IEnumerable<(string Categoria, decimal Valor)> valores) =>
        valores
            .GroupBy(v => Categoria(v.Categoria))
            .ToDictionary(g => g.Key, g => CalculadoraLiquidacion.Redondear(g.Sum(v => CalculadoraLiquidacion.Redondear(v.Valor))));

    private static int Orden(string categoria)
    {
        var i = ConceptoNormalizer.CategoriasCanonicas.ToList().IndexOf(categoria);
        return i < 0 ? int.MaxValue : i;
    }
}
