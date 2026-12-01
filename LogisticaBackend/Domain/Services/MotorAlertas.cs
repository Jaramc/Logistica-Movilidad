using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using LogisticaBackend.Domain.Entities;

namespace LogisticaBackend.Domain.Services;

/// <summary>Lo que el motor necesita saber de un soporte. Sin datos personales.</summary>
public sealed record SoporteParaAlertas(
    int Id,
    TipoSoporte Tipo,
    EstadoSoporte Estado,
    DateOnly? FechaFactura,
    string? NitProveedor,
    string? DvProveedor,
    bool TieneNombreVendedor,
    bool TieneDocumentoVendedor);

public sealed record ReglasAlertas(decimal UmbralRojo);

/// <summary>Todo lo que necesita el motor para un viaje. No toca la base de datos.</summary>
public sealed record ContextoAlertas(
    int ViajeId,
    ModoLiquidacion Modo,
    DateOnly FechaInicio,
    DateOnly? FechaFin,
    DateOnly Hoy,
    ResultadoConciliacion Conciliacion,
    /// <summary>Saldo de la cuenta del conductor antes del cierre de este viaje.</summary>
    decimal SaldoAnterior,
    IReadOnlyList<SoporteParaAlertas> Soportes,
    ReglasAlertas Reglas);

/// <summary>
/// Una alerta vigente. <see cref="Valores"/> son los datos que la dispararon, en texto estable: si
/// cambian, una alerta ya decidida vuelve a abrirse.
/// </summary>
public sealed record AlertaEvaluada(string Codigo, string Clave, NivelAlerta Nivel, string Detalle, int? SoporteId, string Valores)
{
    /// <summary>SHA-256 (hex) de código, nivel y valores.</summary>
    public string ValoresHash => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{Codigo}|{Nivel}|{Valores}")));
}

/// <summary>
/// Motor de alertas (fase 3, bloque 2). Función pura: devuelve las alertas vigentes de un viaje.
/// El reevaluador las aplica en Postgres. Los viajes en modo Planilla no tienen alertas.
/// </summary>
public static class MotorAlertas
{
    public const string A01 = "A01", A02 = "A02", A03 = "A03", A04 = "A04", A05 = "A05", A06 = "A06", A07 = "A07",
        A08 = "A08", A09 = "A09", A12 = "A12", A13 = "A13", A14 = "A14", A15 = "A15";

    /// <summary>
    /// Reservados, sin implementar en esta fase: A10 (peaje fuera de ruta o con otra tarifa) necesita
    /// las tarifas por categoría; A11 (foto de galería o tomada a una pantalla) necesita metadatos de
    /// la app que todavía no existen.
    /// </summary>
    public const string A10 = "A10", A11 = "A11";

    /// <summary>
    /// Alertas de evento: no salen del estado del viaje sino de algo que pasó (un soporte que llegó
    /// tarde). El reevaluador no las resuelve cuando el motor no las devuelve.
    /// </summary>
    public static readonly IReadOnlySet<string> CodigosDeEvento = new HashSet<string> { A15 };

    /// <summary>Días de margen antes del inicio y después del fin del viaje para la fecha de una factura (A06).</summary>
    public const int ToleranciaDiasFecha = 1;

    private static readonly CultureInfo Colombia = CultureInfo.GetCultureInfo("es-CO");

    public static IReadOnlyList<AlertaEvaluada> Evaluar(ContextoAlertas contexto)
    {
        ArgumentNullException.ThrowIfNull(contexto);
        if (contexto.Modo != ModoLiquidacion.Soportes) return [];

        var alertas = new List<AlertaEvaluada>();
        alertas.AddRange(A01DiferenciaPorCategoria(contexto));
        if (A02TotalEscrito(contexto) is { } a02) alertas.Add(a02);
        if (A03SaldoNuevo(contexto) is { } a03) alertas.Add(a03);
        if (A14Porcentaje(contexto) is { } a14) alertas.Add(a14);

        // Las reglas de soportes no miran los rechazados: ya están fuera.
        foreach (var s in contexto.Soportes.Where(s => s.Estado != EstadoSoporte.Rechazado).OrderBy(s => s.Id))
        {
            if (A06Fecha(contexto, s) is { } a06) alertas.Add(a06);
            if (A09Dv(s) is { } a09) alertas.Add(a09);
            if (A12ReciboInformal(s) is { } a12) alertas.Add(a12);
        }
        return alertas;
    }

    // A01: categoría con declarado − (soportado + justificado) > 0. PORCENTAJE va por A14.
    private static IEnumerable<AlertaEvaluada> A01DiferenciaPorCategoria(ContextoAlertas c)
    {
        var conDiferencia = c.Conciliacion.Categorias
            .Where(x => x.Categoria != ConceptoNormalizer.Porcentaje && x.PorJustificar > 0m)
            .ToList();
        var suma = conDiferencia.Sum(x => x.PorJustificar);
        var sumaPasa = suma > c.Reglas.UmbralRojo;
        foreach (var x in conDiferencia)
        {
            var nivel = sumaPasa || x.PorJustificar > c.Reglas.UmbralRojo ? NivelAlerta.Roja : NivelAlerta.Amarilla;
            yield return new AlertaEvaluada(A01, $"{A01}:{x.Categoria}", nivel,
                $"{x.Categoria}: la planilla declara {Pesos(x.Declarado)} y los soportes aceptados y justificaciones suman " +
                $"{Pesos(x.Soportado + x.PorRegla + x.Justificado)}. Faltan {Pesos(x.PorJustificar)}.",
                null, Valores(x.Declarado, x.Soportado, x.Justificado));
        }
    }

    // A02: total de gastos escrito en la planilla ≠ Σ soportes + porcentaje + Σ justificado (el calculado).
    // Roja si la diferencia favorece al conductor.
    private static AlertaEvaluada? A02TotalEscrito(ContextoAlertas c)
    {
        if (c.Conciliacion.TotalGastosEscrito is not { } escrito) return null;
        var calculado = c.Conciliacion.Calculado;
        var diferencia = escrito - calculado;
        if (diferencia == 0m) return null;
        var nivel = diferencia > 0m ? NivelAlerta.Roja : NivelAlerta.Amarilla;
        var quien = diferencia > 0m ? "a favor del conductor" : "a favor de la empresa";
        return new AlertaEvaluada(A02, A02, nivel,
            $"El total de gastos escrito en la planilla ({Pesos(escrito)}) no coincide con los soportes aceptados, el porcentaje " +
            $"y lo justificado ({Pesos(calculado)}): {Pesos(diferencia)} {quien}.",
            null, Valores(escrito, calculado));
    }

    // A03: saldo nuevo declarado ≠ saldo anterior + saldo del viaje calculado.
    private static AlertaEvaluada? A03SaldoNuevo(ContextoAlertas c)
    {
        if (c.Conciliacion.SaldoNuevoDeclarado is not { } declarado) return null;
        var calculado = CalculadoraLiquidacion.Redondear(c.SaldoAnterior + c.Conciliacion.SaldoViajeCalculado);
        if (declarado == calculado) return null;
        return new AlertaEvaluada(A03, A03, NivelAlerta.Roja,
            $"El saldo nuevo escrito en la planilla ({Saldo(declarado)}) no coincide con el calculado ({Saldo(calculado)}: " +
            $"saldo anterior {Saldo(c.SaldoAnterior)} más saldo del viaje {Saldo(c.Conciliacion.SaldoViajeCalculado)}).",
            null, Valores(declarado, calculado));
    }

    // A14: el renglón PORCENTAJE de la planilla no es el calculado por la regla.
    private static AlertaEvaluada? A14Porcentaje(ContextoAlertas c)
    {
        var p = c.Conciliacion.Categorias.FirstOrDefault(x => x.Categoria == ConceptoNormalizer.Porcentaje);
        if (p is null || p.Declarado == 0m || p.Declarado == p.PorRegla) return null;
        return new AlertaEvaluada(A14, A14, NivelAlerta.Amarilla,
            $"La planilla trae {Pesos(p.Declarado)} de porcentaje y la regla da {Pesos(p.PorRegla)}.",
            null, Valores(p.Declarado, p.PorRegla));
    }

    // A06: fecha de la factura fuera del viaje, con un día de margen. Si el viaje sigue abierto, el fin es hoy.
    private static AlertaEvaluada? A06Fecha(ContextoAlertas c, SoporteParaAlertas s)
    {
        if (s.FechaFactura is not { } fecha) return null;
        var fin = c.FechaFin ?? c.Hoy;
        if (fecha >= c.FechaInicio.AddDays(-ToleranciaDiasFecha) && fecha <= fin.AddDays(ToleranciaDiasFecha)) return null;
        var hasta = c.FechaFin is { } f ? Fecha(f) : "hoy";
        return new AlertaEvaluada(A06, $"{A06}:soporte:{s.Id}", NivelAlerta.Amarilla,
            $"Soporte #{s.Id}: la factura es del {Fecha(fecha)} y el viaje va del {Fecha(c.FechaInicio)} a {hasta}.",
            s.Id, $"{fecha:yyyy-MM-dd}|{c.FechaInicio:yyyy-MM-dd}|{c.FechaFin:yyyy-MM-dd}");
    }

    // A09: NIT del proveedor con dígito de verificación inválido.
    private static AlertaEvaluada? A09Dv(SoporteParaAlertas s)
    {
        if (s.NitProveedor is null || !int.TryParse(s.DvProveedor, NumberStyles.None, CultureInfo.InvariantCulture, out var dv)) return null;
        if (NitDian.EsDvValido(s.NitProveedor, dv)) return null;
        return new AlertaEvaluada(A09, $"{A09}:soporte:{s.Id}", NivelAlerta.Amarilla,
            $"Soporte #{s.Id}: el NIT del proveedor tiene un dígito de verificación que no corresponde.",
            s.Id, $"{s.NitProveedor}-{dv}");
    }

    // A12: recibo informal sin nombre o sin documento de quien cobra.
    private static AlertaEvaluada? A12ReciboInformal(SoporteParaAlertas s)
    {
        if (s.Tipo != TipoSoporte.ReciboInformal || (s.TieneNombreVendedor && s.TieneDocumentoVendedor)) return null;
        var falta = (s.TieneNombreVendedor, s.TieneDocumentoVendedor) switch
        {
            (false, false) => "el nombre y el documento",
            (false, true) => "el nombre",
            _ => "el documento",
        };
        return new AlertaEvaluada(A12, $"{A12}:soporte:{s.Id}", NivelAlerta.Amarilla,
            $"Soporte #{s.Id}: el recibo informal no tiene {falta} de quien cobra.",
            s.Id, $"{s.TieneNombreVendedor}|{s.TieneDocumentoVendedor}");
    }

    /// <summary>A15: llegó un soporte después de aprobado el viaje (lo crea la ingesta, que lo rechaza).</summary>
    public static AlertaEvaluada SoporteTardio(int spItemId, decimal? valor) =>
        new(A15, $"{A15}:sp:{spItemId}", NivelAlerta.Amarilla,
            valor is { } v
                ? $"Llegó un soporte de {Pesos(v)} después de aprobado el viaje (elemento {spItemId} de SharePoint). Se rechazó en la ingesta."
                : $"Llegó un soporte después de aprobado el viaje (elemento {spItemId} de SharePoint). Se rechazó en la ingesta.",
            null, $"{spItemId}|{valor?.ToString("0.00", CultureInfo.InvariantCulture)}");

    private static string Valores(params decimal[] valores) =>
        string.Join('|', valores.Select(v => v.ToString("0.00", CultureInfo.InvariantCulture)));

    private static string Pesos(decimal valor) => (valor < 0 ? "−$" : "$") + Math.Abs(valor).ToString("N0", Colombia);

    private static string Saldo(decimal saldo) => saldo switch
    {
        > 0m => $"{Pesos(saldo)} a favor del conductor",
        < 0m => $"{Pesos(-saldo)} a favor de la empresa",
        _ => "$0",
    };

    private static string Fecha(DateOnly fecha) => fecha.ToString("dd/MM/yyyy", Colombia);
}
