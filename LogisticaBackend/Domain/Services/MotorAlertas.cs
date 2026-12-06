using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using LogisticaBackend.Domain.Entities;

namespace LogisticaBackend.Domain.Services;

/// <summary>Otro soporte (de cualquier viaje y conductor, anterior a este) con el mismo dato.</summary>
/// <param name="Criterio">"CUFE", "NIT y número de factura" o "foto".</param>
public sealed record Coincidencia(string Criterio, int OtroSoporteId, int OtroViajeId);

/// <summary>Lo que el motor necesita saber de un soporte.</summary>
/// <param name="Duplicados">A04: soportes anteriores con el mismo CUFE, NIT + número o foto (SHA-256).</param>
/// <param name="Similares">A05: soportes anteriores con una foto casi idéntica (dHash), sin contar las idénticas.</param>
public sealed record SoporteParaAlertas(
    int Id,
    TipoSoporte Tipo,
    EstadoSoporte Estado,
    DateOnly? FechaFactura,
    string? NitProveedor,
    string? DvProveedor,
    bool TieneNombreVendedor,
    bool TieneDocumentoVendedor,
    decimal? ValorLeido = null,
    string? NitComprador = null,
    decimal? ValorImpreso = null,
    string? NitImpreso = null,
    DateOnly? FechaImpresa = null,
    IReadOnlyList<Coincidencia>? Duplicados = null,
    IReadOnlyList<Coincidencia>? Similares = null,
    bool QrSinComparar = false,
    decimal? ValorConductor = null,
    bool LecturaFallida = false);

/// <param name="ToleranciaQr">A08: diferencia máxima entre el valor del QR y el impreso.</param>
/// <param name="DiasPlazoPago">A13: días que puede quedar pendiente la partida del viaje.</param>
public sealed record ReglasAlertas(decimal UmbralRojo, decimal ToleranciaQr = 100m, int DiasPlazoPago = 30);

/// <summary>Partida del CierreViaje del viaje después de la compensación FIFO de la cuenta (A13).</summary>
/// <param name="Desde">Fecha (Colombia) en que se creó la partida: la del cierre.</param>
public sealed record PartidaParaAlertas(decimal Pendiente, DateOnly Desde);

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
    ReglasAlertas Reglas,
    /// <summary>NIT de la empresa (Empresa:Nit). Sin él, A07 no se evalúa.</summary>
    string? EmpresaNit = null,
    /// <summary>Cédula del conductor del viaje (A07). Nunca va en el texto de una alerta.</summary>
    string? CedulaConductor = null,
    /// <summary>Partida del viaje aprobado (A13). Null si no está aprobado.</summary>
    PartidaParaAlertas? Partida = null);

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
    /// Agregados al migrar las marcas de la fase 2 (no estaban en el documento): A16, el valor que
    /// escribió el conductor difiere del leído en más de $1.000; A17, la lectura falló en todos los
    /// intentos y el soporte quedó sin lectura.
    /// </summary>
    public const string A16 = "A16", A17 = "A17";

    /// <summary>A16: diferencia máxima entre el valor del conductor y el leído.</summary>
    public const decimal ToleranciaValorConductor = 1_000m;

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
        if (A13SinPago(contexto) is { } a13) alertas.Add(a13);

        // Las reglas de soportes no miran los rechazados: ya están fuera.
        foreach (var s in contexto.Soportes.Where(s => s.Estado != EstadoSoporte.Rechazado).OrderBy(s => s.Id))
        {
            if (A04Duplicado(s) is { } a04) alertas.Add(a04);
            if (A05FotoCasiIdentica(s) is { } a05) alertas.Add(a05);
            if (A06Fecha(contexto, s) is { } a06) alertas.Add(a06);
            if (A07Comprador(contexto, s) is { } a07) alertas.Add(a07);
            if (A08QrContraImpreso(contexto, s) is { } a08) alertas.Add(a08);
            if (A08SinComparar(s) is { } a08SinComparar) alertas.Add(a08SinComparar);
            if (A09Dv(s) is { } a09) alertas.Add(a09);
            if (A12ReciboInformal(s) is { } a12) alertas.Add(a12);
            if (A16ValorDistinto(s) is { } a16) alertas.Add(a16);
            if (A17LecturaFallida(s) is { } a17) alertas.Add(a17);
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

    // A13: viaje aprobado cuya partida (FIFO) sigue pendiente después del plazo, sin pago ni descuento que la salde.
    private static AlertaEvaluada? A13SinPago(ContextoAlertas c)
    {
        if (c.Partida is not { } p || p.Pendiente == 0m) return null;
        if (c.Hoy.DayNumber - p.Desde.DayNumber <= c.Reglas.DiasPlazoPago) return null;
        return new AlertaEvaluada(A13, A13, NivelAlerta.Amarilla,
            $"El viaje se aprobó el {Fecha(p.Desde)} y tiene {Saldo(p.Pendiente)} pendiente desde hace más de {c.Reglas.DiasPlazoPago} días, " +
            "sin pago ni descuento de nómina que lo salde.",
            null, $"{p.Pendiente.ToString("0.00", CultureInfo.InvariantCulture)}|{p.Desde:yyyy-MM-dd}");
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

    // A04: duplicado en cualquier viaje de cualquier conductor (CUFE, NIT + número o foto). Va en el más reciente.
    private static AlertaEvaluada? A04Duplicado(SoporteParaAlertas s)
    {
        if (s.Duplicados is not { Count: > 0 } duplicados) return null;
        var lista = duplicados.OrderBy(d => d.Criterio, StringComparer.Ordinal).ThenBy(d => d.OtroSoporteId).ToList();
        return new AlertaEvaluada(A04, $"{A04}:soporte:{s.Id}", NivelAlerta.Roja,
            $"Soporte #{s.Id}: " + string.Join("; ", lista.Select(d => $"{Mismo(d.Criterio)} que el soporte #{d.OtroSoporteId} (viaje #{d.OtroViajeId})")) + ".",
            s.Id, string.Join('|', lista.Select(d => $"{d.Criterio}:{d.OtroSoporteId}")));
    }

    // A05: foto casi idéntica (dHash) a otra ya subida en otro soporte.
    private static AlertaEvaluada? A05FotoCasiIdentica(SoporteParaAlertas s)
    {
        if (s.Similares is not { Count: > 0 } similares) return null;
        var lista = similares.OrderBy(d => d.OtroSoporteId).ToList();
        return new AlertaEvaluada(A05, $"{A05}:soporte:{s.Id}", NivelAlerta.Roja,
            $"Soporte #{s.Id}: una foto es casi idéntica a la de " +
            string.Join(", ", lista.Select(d => $"el soporte #{d.OtroSoporteId} (viaje #{d.OtroViajeId})")) + ".",
            s.Id, string.Join('|', lista.Select(d => d.OtroSoporteId)));
    }

    // A07: factura electrónica cuyo comprador no es la empresa ni el conductor. Tiquetes y POS no.
    private static AlertaEvaluada? A07Comprador(ContextoAlertas c, SoporteParaAlertas s)
    {
        if (s.Tipo != TipoSoporte.FacturaElectronica || s.NitComprador is not { } comprador || string.IsNullOrWhiteSpace(c.EmpresaNit)) return null;
        if (MismoDocumento(comprador, c.EmpresaNit) || MismoDocumento(comprador, c.CedulaConductor)) return null;
        return new AlertaEvaluada(A07, $"{A07}:soporte:{s.Id}", NivelAlerta.Amarilla,
            $"Soporte #{s.Id}: la factura electrónica está a nombre de otro comprador (ni la empresa ni el conductor).",
            s.Id, comprador);
    }

    // A08: el QR no coincide con lo impreso (valor ± tolerancia, NIT del emisor o fecha).
    private static AlertaEvaluada? A08QrContraImpreso(ContextoAlertas c, SoporteParaAlertas s)
    {
        var diferencias = new List<string>();
        if (s.ValorLeido is { } qr && s.ValorImpreso is { } impreso && Math.Abs(qr - impreso) > c.Reglas.ToleranciaQr)
            diferencias.Add($"el valor ({Pesos(qr)} en el QR, {Pesos(impreso)} impreso)");
        if (s.NitProveedor is { } nitQr && s.NitImpreso is { } nitImpreso && nitQr != nitImpreso)
            diferencias.Add("el NIT del emisor");
        if (s.FechaFactura is { } fechaQr && s.FechaImpresa is { } fechaImpresa && fechaQr != fechaImpresa)
            diferencias.Add($"la fecha ({Fecha(fechaQr)} en el QR, {Fecha(fechaImpresa)} impresa)");
        if (diferencias.Count == 0) return null;
        return new AlertaEvaluada(A08, $"{A08}:soporte:{s.Id}", NivelAlerta.Roja,
            $"Soporte #{s.Id}: el QR no coincide con lo impreso en " + string.Join(", ", diferencias) + ".",
            s.Id, $"{s.ValorLeido?.ToString("0.00", CultureInfo.InvariantCulture)}|{s.ValorImpreso?.ToString("0.00", CultureInfo.InvariantCulture)}|" +
                  $"{s.NitProveedor}|{s.NitImpreso}|{s.FechaFactura:yyyy-MM-dd}|{s.FechaImpresa:yyyy-MM-dd}");
    }

    // A08 sin comparar: la lectura de lo impreso con Azure se rechazó o se agotaron los intentos.
    private static AlertaEvaluada? A08SinComparar(SoporteParaAlertas s) => s.QrSinComparar
        ? new AlertaEvaluada(A08, $"{A08}:sincomparar:{s.Id}", NivelAlerta.Amarilla, "No se pudo comparar el QR con lo impreso.", s.Id, "sin-comparar")
        : null;

    private static string Mismo(string criterio) => criterio switch
    {
        "foto" => "misma foto",
        _ => $"mismo {criterio}",
    };

    /// <summary>Mismo número de documento; acepta que uno traiga el DV pegado al final.</summary>
    public static bool MismoDocumento(string? a, string? b)
    {
        var x = Digitos(a);
        var y = Digitos(b);
        if (x.Length == 0 || y.Length == 0) return false;
        if (x == y) return true;
        var (largo, corto) = x.Length > y.Length ? (x, y) : (y, x);
        return largo.Length == corto.Length + 1 && largo.StartsWith(corto, StringComparison.Ordinal)
            && NitDian.CalcularDv(corto) == largo[^1] - '0';
    }

    private static string Digitos(string? texto) => texto is null ? string.Empty : new string(texto.Where(char.IsAsciiDigit).ToArray());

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

    // A16: el valor que escribió el conductor y el leído difieren en más de $1.000.
    private static AlertaEvaluada? A16ValorDistinto(SoporteParaAlertas s)
    {
        if (s.ValorConductor is not { } conductor || s.ValorLeido is not { } leido || Math.Abs(conductor - leido) <= ToleranciaValorConductor) return null;
        return new AlertaEvaluada(A16, $"{A16}:soporte:{s.Id}", NivelAlerta.Amarilla,
            $"Soporte #{s.Id}: el conductor escribió {Pesos(conductor)} y se leyó {Pesos(leido)}.",
            s.Id, Valores(conductor, leido));
    }

    // A17: la lectura falló en todos los intentos y el soporte quedó sin lectura.
    private static AlertaEvaluada? A17LecturaFallida(SoporteParaAlertas s) => s.LecturaFallida
        ? new AlertaEvaluada(A17, $"{A17}:soporte:{s.Id}", NivelAlerta.Amarilla,
            $"Soporte #{s.Id}: no se pudo leer después de todos los intentos; revísalo a mano.", s.Id, "lectura-fallida")
        : null;

    /// <summary>A15: llegó un soporte después de aprobado el viaje (lo crea la ingesta, que lo rechaza).</summary>
    public static AlertaEvaluada SoporteTardio(int spItemId, decimal? valor) =>
        new(A15, $"{A15}:sp:{spItemId}", NivelAlerta.Amarilla,
            valor is { } v
                ? $"Llegó un soporte de {Pesos(v)} después de aprobado el viaje (elemento {spItemId} de SharePoint). Se rechazó en la ingesta."
                : $"Llegó un soporte después de aprobado el viaje (elemento {spItemId} de SharePoint). Se rechazó en la ingesta.",
            null, $"{spItemId}|{valor?.ToString("0.00", CultureInfo.InvariantCulture)}");

    /// <summary>
    /// A15: el conductor editó un soporte cuando el viaje ya estaba aprobado. Los archivos nuevos quedan
    /// como evidencia y no cambian el saldo. Una alerta por cada edición distinta (la huella de la app).
    /// </summary>
    public static AlertaEvaluada SoporteEditadoTrasAprobacion(int spItemId, int soporteId, string huella) =>
        new(A15, $"{A15}:ed:{spItemId}:{huella[..Math.Min(12, huella.Length)]}", NivelAlerta.Amarilla,
            $"El conductor cambió un soporte después de aprobado el viaje (elemento {spItemId} de SharePoint). " +
            "Los archivos nuevos quedaron como evidencia; no cambian los valores ni el saldo.",
            soporteId, $"{spItemId}|{huella}");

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
