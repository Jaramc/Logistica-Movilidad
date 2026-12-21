using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Domain.Services;
using Shouldly;

namespace LogisticaBackend.Tests;

/// <summary>Fase 3, bloque 2 (a): MotorAlertas, una prueba por regla (dispara y no dispara).</summary>
public class MotorAlertasTests
{
    private static readonly DateOnly Inicio = new(2026, 6, 13);
    private static readonly DateOnly Fin = new(2026, 6, 19);

    private static ContextoAlertas Contexto(
        RenglonDeclarado[]? renglones = null,
        SoporteConciliado[]? soportados = null,
        JustificacionConciliada[]? justificaciones = null,
        decimal flete = 0m,
        decimal? escrito = null,
        decimal? saldoNuevo = null,
        decimal saldoAnterior = 0m,
        decimal[]? traslados = null,
        SoporteParaAlertas[]? soportes = null,
        DateOnly? fin = null,
        bool sinFin = false,
        ModoLiquidacion modo = ModoLiquidacion.Soportes) =>
        new(1, modo, Inicio, sinFin ? null : fin ?? Fin, new DateOnly(2026, 6, 25),
            ConciliacionViaje.Calcular(new EntradaConciliacion(renglones ?? [], soportados ?? [], justificaciones ?? [], traslados ?? [],
                flete, 0.10m, RedondeoPorcentaje.Abajo, escrito, saldoNuevo)),
            saldoAnterior, soportes ?? [], new ReglasAlertas(50_000m));

    private static SoporteParaAlertas Soporte(int id, TipoSoporte tipo = TipoSoporte.FacturaElectronica, EstadoSoporte estado = EstadoSoporte.Leido,
        DateOnly? fecha = null, string? nit = null, string? dv = null, bool nombre = true, bool documento = true) =>
        new(id, tipo, estado, fecha, nit, dv, nombre, documento);

    private static IReadOnlyList<AlertaEvaluada> De(ContextoAlertas c, string codigo) =>
        MotorAlertas.Evaluar(c).Where(a => a.Codigo == codigo).ToList();

    // ------------------------------------------------------------ A01

    [Fact]
    public void A01_DiferenciaPequena_Amarilla()
    {
        var a = De(Contexto(renglones: [new("PARQUEO", 80_000m)], soportados: [new("PARQUEO", 50_000m)]), "A01").Single();
        a.Clave.ShouldBe("A01:PARQUEO");
        a.Nivel.ShouldBe(NivelAlerta.Amarilla);
        a.Detalle.ShouldContain("Faltan $30.000");
    }

    [Fact]
    public void A01_UnaCategoriaPasaDelUmbral_Roja()
    {
        var alertas = De(Contexto(renglones: [new("PARQUEO", 60_001m), new("ASEO", 10_000m)]), "A01");
        alertas.Single(a => a.Clave == "A01:PARQUEO").Nivel.ShouldBe(NivelAlerta.Roja);
        // La suma (70.001) también pasa: todas quedan rojas.
        alertas.Single(a => a.Clave == "A01:ASEO").Nivel.ShouldBe(NivelAlerta.Roja);
    }

    [Fact]
    public void A01_LaSumaPasaDelUmbral_TodasRojas()
    {
        var alertas = De(Contexto(renglones: [new("PARQUEO", 30_000m), new("ASEO", 30_000m)]), "A01");
        alertas.Count.ShouldBe(2);
        alertas.ShouldAllBe(a => a.Nivel == NivelAlerta.Roja);
    }

    [Fact]
    public void A01_ExactamenteElUmbral_Amarilla() =>
        De(Contexto(renglones: [new("PARQUEO", 50_000m)]), "A01").Single().Nivel.ShouldBe(NivelAlerta.Amarilla);

    [Fact]
    public void A01_CubiertaConSoporteOJustificacion_NoDispara()
    {
        De(Contexto(renglones: [new("PARQUEO", 50_000m)], soportados: [new("PARQUEO", 50_000m)]), "A01").ShouldBeEmpty();
        De(Contexto(renglones: [new("PARQUEO", 50_000m)], soportados: [new("PARQUEO", 20_000m)],
            justificaciones: [new("PARQUEO", 30_000m)]), "A01").ShouldBeEmpty();
        // Soportado mayor que declarado tampoco.
        De(Contexto(renglones: [new("PARQUEO", 50_000m)], soportados: [new("PARQUEO", 70_000m)]), "A01").ShouldBeEmpty();
    }

    [Fact]
    public void A01_NoMiraElPorcentaje() =>
        De(Contexto(renglones: [new("PORCENTAJE", 900_000m)], flete: 1_000_000m), "A01").ShouldBeEmpty();

    // ------------------------------------------------------------ A02

    [Fact]
    public void A02_EscritoMayor_FavoreceAlConductor_Roja()
    {
        var a = De(Contexto(soportados: [new("ACPM", 100_000m)], flete: 1_000_000m, escrito: 250_000m), "A02").Single();
        a.Nivel.ShouldBe(NivelAlerta.Roja);
        a.Detalle.ShouldContain("$50.000 a favor del conductor");
    }

    [Fact]
    public void A02_EscritoMenor_Amarilla() =>
        De(Contexto(soportados: [new("ACPM", 100_000m)], flete: 1_000_000m, escrito: 150_000m), "A02").Single().Nivel.ShouldBe(NivelAlerta.Amarilla);

    [Fact]
    public void A02_IgualOSinPlanilla_NoDispara()
    {
        De(Contexto(soportados: [new("ACPM", 100_000m)], flete: 1_000_000m, escrito: 200_000m), "A02").ShouldBeEmpty();
        De(Contexto(soportados: [new("ACPM", 100_000m)], flete: 1_000_000m, escrito: null), "A02").ShouldBeEmpty();
    }

    [Fact]
    public void A02_LoJustificadoCuenta()
    {
        // Escrito − (Σ soportes + porcentaje + Σ justificado) = 0: no hay alerta.
        De(Contexto(renglones: [new("ACPM", 150_000m)], soportados: [new("ACPM", 100_000m)], justificaciones: [new("ACPM", 50_000m)],
            escrito: 150_000m), "A02").ShouldBeEmpty();
        De(Contexto(renglones: [new("ACPM", 150_000m)], soportados: [new("ACPM", 100_000m)], justificaciones: [new("ACPM", 30_000m)],
            escrito: 150_000m), "A02").Single().Detalle.ShouldContain("$20.000 a favor del conductor");
    }

    // ------------------------------------------------------------ A03

    [Fact]
    public void A03_SaldoNuevoDistinto_Roja()
    {
        // Calculado: anterior 10.000 + viaje (100.000 − 80.000) = 30.000.
        var a = De(Contexto(soportados: [new("ACPM", 100_000m)], traslados: [80_000m], saldoAnterior: 10_000m, saldoNuevo: 35_000m), "A03").Single();
        a.Nivel.ShouldBe(NivelAlerta.Roja);
        a.Detalle.ShouldContain("$30.000 a favor del conductor");
    }

    [Fact]
    public void A03_IgualOSinDeclarar_NoDispara()
    {
        De(Contexto(soportados: [new("ACPM", 100_000m)], traslados: [80_000m], saldoAnterior: 10_000m, saldoNuevo: 30_000m), "A03").ShouldBeEmpty();
        De(Contexto(soportados: [new("ACPM", 100_000m)], traslados: [80_000m], saldoNuevo: null), "A03").ShouldBeEmpty();
    }

    // ------------------------------------------------------------ A06

    [Fact]
    public void A06_FechaFueraDelViaje_Amarilla()
    {
        var a = De(Contexto(soportes: [Soporte(7, fecha: new DateOnly(2026, 6, 11))]), "A06").Single();
        a.Clave.ShouldBe("A06:soporte:7");
        a.SoporteId.ShouldBe(7);
        a.Nivel.ShouldBe(NivelAlerta.Amarilla);
        De(Contexto(soportes: [Soporte(7, fecha: new DateOnly(2026, 6, 21))]), "A06").Count.ShouldBe(1);
    }

    [Fact]
    public void A06_DentroOConUnDiaDeMargen_NoDispara()
    {
        De(Contexto(soportes: [Soporte(7, fecha: new DateOnly(2026, 6, 12)), Soporte(8, fecha: new DateOnly(2026, 6, 20)),
            Soporte(9, fecha: null)]), "A06").ShouldBeEmpty();
    }

    [Fact]
    public void A06_ViajeAbierto_ElFinEsHoy()
    {
        De(Contexto(sinFin: true, soportes: [Soporte(7, fecha: new DateOnly(2026, 6, 26))]), "A06").ShouldBeEmpty(); // hoy 25 + 1
        De(Contexto(sinFin: true, soportes: [Soporte(7, fecha: new DateOnly(2026, 6, 27))]), "A06").Single().Detalle.ShouldContain("a hoy");
    }

    // ------------------------------------------------------------ A09

    [Fact]
    public void A09_DvInvalido_Amarilla()
    {
        var a = De(Contexto(soportes: [Soporte(3, nit: "800197268", dv: "5")]), "A09").Single();
        a.Nivel.ShouldBe(NivelAlerta.Amarilla);
        a.Detalle.ShouldNotContain("800197268"); // sin el número en el texto
    }

    [Fact]
    public void A09_DvValidoOSinDv_NoDispara() =>
        De(Contexto(soportes: [Soporte(3, nit: "800197268", dv: "4"), Soporte(4, nit: "800197268", dv: null), Soporte(5)]), "A09").ShouldBeEmpty();

    // ------------------------------------------------------------ A12

    [Theory]
    [InlineData(false, true, "el nombre")]
    [InlineData(true, false, "el documento")]
    [InlineData(false, false, "el nombre y el documento")]
    public void A12_ReciboInformalIncompleto_Amarilla(bool nombre, bool documento, string falta)
    {
        var a = De(Contexto(soportes: [Soporte(4, TipoSoporte.ReciboInformal, nombre: nombre, documento: documento)]), "A12").Single();
        a.Nivel.ShouldBe(NivelAlerta.Amarilla);
        a.Detalle.ShouldContain($"no tiene {falta} de quien cobra");
    }

    [Fact]
    public void A12_ReciboCompletoUOtroTipo_NoDispara() =>
        De(Contexto(soportes: [Soporte(4, TipoSoporte.ReciboInformal), Soporte(5, TipoSoporte.ReciboPOS, nombre: false, documento: false)]), "A12")
            .ShouldBeEmpty();

    // ------------------------------------------------------------ A14

    [Fact]
    public void A14_PorcentajeDistintoDeLaRegla_Amarilla()
    {
        var a = De(Contexto(renglones: [new("PORCENTAJE", 700_000m)], flete: 6_976_800m), "A14").Single();
        a.Nivel.ShouldBe(NivelAlerta.Amarilla);
        a.Detalle.ShouldContain("$700.000");
    }

    [Fact]
    public void A14_IgualOSinRenglon_NoDispara()
    {
        De(Contexto(renglones: [new("PORCENTAJE", 697_600m)], flete: 6_976_800m), "A14").ShouldBeEmpty();
        De(Contexto(flete: 6_976_800m), "A14").ShouldBeEmpty();
    }

    // ------------------------------------------------------------ A15 y generales

    [Fact]
    public void A15_SoporteTardio_UnaClavePorElemento()
    {
        var a = MotorAlertas.SoporteTardio(321, 45_000m);
        a.Codigo.ShouldBe("A15");
        a.Clave.ShouldBe("A15:sp:321");
        a.Nivel.ShouldBe(NivelAlerta.Amarilla);
        a.Detalle.ShouldContain("$45.000");
        MotorAlertas.CodigosDeEvento.ShouldContain("A15");
    }

    [Fact]
    public void ModoPlanilla_SinAlertas() =>
        MotorAlertas.Evaluar(Contexto(modo: ModoLiquidacion.Planilla, renglones: [new("PARQUEO", 900_000m)], escrito: 900_000m, saldoNuevo: 1m,
            soportes: [Soporte(4, TipoSoporte.ReciboInformal, nombre: false)])).ShouldBeEmpty();

    [Fact]
    public void SoporteRechazado_NoGeneraAlertasDeSoporte() =>
        MotorAlertas.Evaluar(Contexto(soportes: [Soporte(4, TipoSoporte.ReciboInformal, EstadoSoporte.Rechazado, new DateOnly(2020, 1, 1),
            "800197268", "5", nombre: false)])).ShouldBeEmpty();

    [Fact]
    public void ValoresHash_EstableYCambiaConLosValoresOElNivel()
    {
        AlertaEvaluada A01(decimal declarado) => De(Contexto(renglones: [new("PARQUEO", declarado)]), "A01").Single();
        A01(30_000m).ValoresHash.ShouldBe(A01(30_000m).ValoresHash);
        A01(30_000m).ValoresHash.ShouldMatch("^[0-9a-f]{64}$");
        A01(30_000m).ValoresHash.ShouldNotBe(A01(40_000m).ValoresHash);
        (A01(30_000m) with { Nivel = NivelAlerta.Roja }).ValoresHash.ShouldNotBe(A01(30_000m).ValoresHash);
    }

    [Fact]
    public void Evaluar_EsDeterminista()
    {
        var c = Contexto(renglones: [new("PARQUEO", 80_000m), new("PORCENTAJE", 1m)], flete: 1_000_000m, escrito: 80_001m, saldoNuevo: 5m,
            soportes: [Soporte(2, TipoSoporte.ReciboInformal, nombre: false), Soporte(1, fecha: new DateOnly(2020, 1, 1))]);
        MotorAlertas.Evaluar(c).Select(a => (a.Clave, a.ValoresHash)).ShouldBe(MotorAlertas.Evaluar(c).Select(a => (a.Clave, a.ValoresHash)));
        MotorAlertas.Evaluar(c).Select(a => a.Codigo).Distinct().Order().ShouldBe(["A01", "A02", "A03", "A06", "A12", "A14"]);
    }

    // ------------------------------------------------------------ Semáforo

    [Theory]
    [InlineData(NivelAlerta.Roja, EstadoAlerta.Abierta, Semaforo.Rojo)]
    [InlineData(NivelAlerta.Roja, EstadoAlerta.Aceptada, Semaforo.Rojo)]
    [InlineData(NivelAlerta.Roja, EstadoAlerta.Rechazada, Semaforo.Rojo)]       // un problema real no deja el viaje en verde
    [InlineData(NivelAlerta.Amarilla, EstadoAlerta.Rechazada, Semaforo.Verde)]
    [InlineData(NivelAlerta.Roja, EstadoAlerta.Resuelta, Semaforo.Verde)]
    [InlineData(NivelAlerta.Amarilla, EstadoAlerta.Abierta, Semaforo.Amarillo)]
    [InlineData(NivelAlerta.Amarilla, EstadoAlerta.Aceptada, Semaforo.Verde)]
    [InlineData(NivelAlerta.Amarilla, EstadoAlerta.Resuelta, Semaforo.Verde)]
    public void Semaforo_PorAlerta(NivelAlerta nivel, EstadoAlerta estado, Semaforo esperado) =>
        SemaforoViaje.Calcular([(nivel, estado)]).ShouldBe(esperado);

    [Fact]
    public void Semaforo_RojoGanaAAmarillo_YSinAlertasEsVerde()
    {
        SemaforoViaje.Calcular([(NivelAlerta.Amarilla, EstadoAlerta.Abierta), (NivelAlerta.Roja, EstadoAlerta.Aceptada)]).ShouldBe(Semaforo.Rojo);
        SemaforoViaje.Calcular([]).ShouldBe(Semaforo.Verde);
    }

    // ------------------------------------------------------------ A04, A05, A07, A08 (bloque 2b)

    private static SoporteParaAlertas Factura(int id, string? comprador = null, decimal? leido = null, decimal? impreso = null,
        string? nit = null, string? nitImpreso = null, DateOnly? fecha = null, DateOnly? fechaImpresa = null,
        TipoSoporte tipo = TipoSoporte.FacturaElectronica, Coincidencia[]? duplicados = null, FotoParecida[]? similares = null,
        string? numero = null, decimal? aceptado = null) =>
        new(id, tipo, EstadoSoporte.Leido, fecha, nit, null, true, true, leido, comprador, impreso, nitImpreso, fechaImpresa, duplicados, similares,
            ValorAceptado: aceptado, NumeroFactura: numero);

    private static ContextoAlertas ConEmpresa(params SoporteParaAlertas[] soportes) =>
        Contexto(soportes: soportes) with { EmpresaNit = "900123456", CedulaConductor = "1020304050" };

    [Fact]
    public void A04_Duplicado_RojaEnElMasReciente()
    {
        var a = De(ConEmpresa(Factura(20, duplicados: [new("CUFE", 12, 3), new("foto", 15, 4)])), "A04").Single();
        a.Clave.ShouldBe("A04:soporte:20");
        a.Nivel.ShouldBe(NivelAlerta.Roja);
        a.SoporteId.ShouldBe(20);
        a.Detalle.ShouldBe("Soporte #20: mismo CUFE que el soporte #12 (viaje #3); misma foto que el soporte #15 (viaje #4).");
    }

    [Fact]
    public void A04_SinDuplicados_NoDispara() =>
        De(ConEmpresa(Factura(20, duplicados: []), Factura(21)), "A04").ShouldBeEmpty();

    private static readonly DateOnly Dia = new(2026, 11, 2);

    private static AlertaEvaluada? A05(SoporteParaAlertas s) => De(ConEmpresa(s), "A05").SingleOrDefault();

    [Fact]
    public void A05_MismasLecturas_Roja()
    {
        var a = A05(Factura(20, leido: 18_700m, fecha: Dia, numero: "T-1001", similares: [new(9, 2, 18_650m, Dia, "t 1001")]))!;
        a.Clave.ShouldBe("A05:soporte:20");
        a.Nivel.ShouldBe(NivelAlerta.Roja);
        a.SoporteId.ShouldBe(20);
        a.Detalle.ShouldBe("Foto casi idéntica a la del soporte #9, con el mismo valor y fecha.");
        A05(Factura(21, similares: [])).ShouldBeNull();
    }

    [Theory]
    [InlineData(23_900, "2026-11-02", "T-2002", "T-1001")] // misma caseta: otro número y otro valor
    [InlineData(18_801, "2026-11-02", null, null)]         // más de $100 de diferencia
    [InlineData(18_700, "2026-11-03", null, null)]         // otra fecha
    [InlineData(18_700, "2026-11-02", "T-2002", "T-1001")] // mismo valor y fecha, otro número
    [InlineData(null, null, "T-2002", "T-1001")]           // sin valor ni fecha, pero otro número
    public void A05_LecturasDistintas_SinAlerta(int? valor, string? fecha, string? numero, string? otroNumero) =>
        A05(Factura(20, leido: valor, fecha: fecha is null ? null : DateOnly.Parse(fecha), numero: numero,
            similares: [new(9, 2, 18_700m, Dia, otroNumero)])).ShouldBeNull();

    [Theory]
    [InlineData(null, "2026-11-02")]
    [InlineData(18_700, null)]
    public void A05_FaltaValorOFecha_Amarilla(int? valor, string? fecha)
    {
        var a = A05(Factura(20, leido: valor, fecha: fecha is null ? null : DateOnly.Parse(fecha), similares: [new(9, 2, 18_700m, Dia)]))!;
        a.Nivel.ShouldBe(NivelAlerta.Amarilla);
        a.Detalle.ShouldBe("Foto parecida a la del soporte #9; no se pudo comparar el valor o la fecha.");
        // También si al otro le falta.
        A05(Factura(20, leido: 18_700m, fecha: Dia, similares: [new(9, 2, null, Dia)]))!.Nivel.ShouldBe(NivelAlerta.Amarilla);
    }

    [Fact]
    public void A05_MientrasAlgunoSigaSinLeer_NoSeEvalua()
    {
        // El nuevo todavía en Recibido: sin alerta, aunque no tenga lecturas.
        A05(Factura(20, similares: [new(9, 2, 18_700m, Dia)]) with { Estado = EstadoSoporte.Recibido }).ShouldBeNull();
        // El anterior todavía en Recibido: ese par no cuenta.
        A05(Factura(20, leido: 18_700m, fecha: Dia, similares: [new(9, 2, null, null, SinLeer: true)])).ShouldBeNull();
        // Si hay otro par ya leído, ese sí cuenta.
        A05(Factura(20, leido: 18_700m, fecha: Dia, similares: [new(9, 2, null, null, SinLeer: true), new(12, 2, 18_700m, Dia)]))!
            .Detalle.ShouldBe("Foto casi idéntica a la del soporte #12, con el mismo valor y fecha.");
    }

    [Fact]
    public void A05_ElValorAceptadoPrevaleceSobreElLeido()
    {
        A05(Factura(20, leido: 18_700m, aceptado: 23_900m, fecha: Dia, similares: [new(9, 2, 18_700m, Dia)])).ShouldBeNull();
        A05(Factura(20, leido: 23_900m, aceptado: 18_700m, fecha: Dia, similares: [new(9, 2, 18_700m, Dia)]))!.Nivel.ShouldBe(NivelAlerta.Roja);
    }

    [Fact]
    public void A05_VariosParecidos_ManaElMasGraveYNombraSoloEsos()
    {
        var a = A05(Factura(20, leido: 18_700m, fecha: Dia, similares:
            [new(12, 2, 18_700m, Dia), new(9, 2, 18_700m, Dia), new(15, 3, null, null), new(11, 3, 50_000m, Dia)]))!;
        a.Nivel.ShouldBe(NivelAlerta.Roja);
        a.Detalle.ShouldBe("Foto casi idéntica a las de los soportes #9 y #12, con el mismo valor y fecha.");
    }

    [Fact]
    public void A05_CambiaUnaLectura_CambiaElHash()
    {
        var antes = A05(Factura(20, leido: 18_700m, fecha: Dia, similares: [new(9, 2, null, Dia)]))!;
        var despues = A05(Factura(20, leido: 18_700m, fecha: Dia, similares: [new(9, 2, null, Dia.AddDays(1))]))!;
        antes.Nivel.ShouldBe(despues.Nivel);
        antes.ValoresHash.ShouldNotBe(despues.ValoresHash);
    }

    [Theory]
    [InlineData("800111222", true)]    // un tercero
    [InlineData("900123456", false)]   // la empresa
    [InlineData("9001234568", false)]  // la empresa con el DV pegado
    [InlineData("1020304050", false)]  // la cédula del conductor
    [InlineData("9001234567", true)]   // DV equivocado: no es la empresa
    [InlineData("9001234561", true)]   // DV equivocado (el de NitDian es 8)
    public void A07_CompradorDeLaFactura(string comprador, bool dispara)
    {
        var alertas = De(ConEmpresa(Factura(20, comprador: comprador)), "A07");
        alertas.Count.ShouldBe(dispara ? 1 : 0);
        if (dispara)
        {
            alertas[0].Nivel.ShouldBe(NivelAlerta.Amarilla);
            alertas[0].Detalle.ShouldNotContain(comprador); // sin el documento en el texto
        }
    }

    [Fact]
    public void A07_TiquetesPosSinCompradorOSinNitDeLaEmpresa_NoDispara()
    {
        De(ConEmpresa(Factura(20, comprador: "800111222", tipo: TipoSoporte.TiquetePeaje),
            Factura(21, comprador: "800111222", tipo: TipoSoporte.ReciboPOS), Factura(22, comprador: null)), "A07").ShouldBeEmpty();
        De(Contexto(soportes: [Factura(20, comprador: "800111222")]), "A07").ShouldBeEmpty(); // Empresa:Nit sin configurar
    }

    [Fact]
    public void A08_ValorFueraDeLaTolerancia_Roja()
    {
        var a = De(ConEmpresa(Factura(20, leido: 52_000m, impreso: 52_101m)), "A08").Single();
        a.Nivel.ShouldBe(NivelAlerta.Roja);
        a.Detalle.ShouldContain("el valor ($52.000 en el QR, $52.101 impreso)");
        De(ConEmpresa(Factura(20, leido: 52_000m, impreso: 52_100m)), "A08").ShouldBeEmpty(); // ± $100
    }

    [Fact]
    public void A08_NitOFechaDistintos_Roja()
    {
        De(ConEmpresa(Factura(20, nit: "900123456", nitImpreso: "800197268")), "A08").Single().Detalle.ShouldContain("el NIT del emisor");
        De(ConEmpresa(Factura(20, fecha: new DateOnly(2026, 6, 14), fechaImpresa: new DateOnly(2026, 6, 15))), "A08").Single()
            .Detalle.ShouldContain("la fecha (14/06/2026 en el QR, 15/06/2026 impresa)");
    }

    [Fact]
    public void A08_SinLecturaDobleOIguales_NoDispara()
    {
        De(ConEmpresa(Factura(20, leido: 52_000m, nit: "900123456", fecha: new DateOnly(2026, 6, 14))), "A08").ShouldBeEmpty();
        De(ConEmpresa(Factura(20, leido: 52_000m, impreso: 52_000m, nit: "900123456", nitImpreso: "900123456",
            fecha: new DateOnly(2026, 6, 14), fechaImpresa: new DateOnly(2026, 6, 14))), "A08").ShouldBeEmpty();
    }

    [Theory]
    [InlineData("900123456", "9001234568", true)]   // DV que calcula NitDian
    [InlineData("9001234568", "900123456", true)]
    [InlineData("900123456", "9001234561", false)]  // DV que no corresponde
    [InlineData("900123456", "900.123.456-8", true)]
    [InlineData("900123456", "90012345", false)]
    [InlineData("900123456", null, false)]
    public void MismoDocumento_SoloAceptaElDvCorrecto(string a, string? b, bool esperado) =>
        MotorAlertas.MismoDocumento(a, b).ShouldBe(esperado);

    [Fact]
    public void A08_SinComparar_AmarillaConSuPropiaClave()
    {
        var a = De(ConEmpresa(Factura(20) with { QrSinComparar = true }), "A08").Single();
        a.Clave.ShouldBe("A08:sincomparar:20");
        a.Nivel.ShouldBe(NivelAlerta.Amarilla);
        a.Detalle.ShouldBe("No se pudo comparar el QR con lo impreso.");
        a.SoporteId.ShouldBe(20);
        De(ConEmpresa(Factura(20)), "A08").ShouldBeEmpty();
    }

    [Fact]
    public void A10YA11_ReservadosSinImplementar()
    {
        MotorAlertas.A10.ShouldBe("A10");
        MotorAlertas.A11.ShouldBe("A11");
        var todo = ConEmpresa(Factura(20, comprador: "800111222", leido: 1m, impreso: 999m, duplicados: [new("CUFE", 1, 1)], similares: [new(2, 1)]));
        MotorAlertas.Evaluar(todo).ShouldNotContain(a => a.Codigo == "A10" || a.Codigo == "A11");
    }

    // ------------------------------------------------------------ A13 (bloque 2c)

    private static ContextoAlertas ConPartida(decimal pendiente, int diasDesdeElCierre) =>
        Contexto() with { Partida = new PartidaParaAlertas(pendiente, new DateOnly(2026, 6, 25).AddDays(-diasDesdeElCierre)) };

    [Fact]
    public void A13_PendienteDespuesDelPlazo_Amarilla()
    {
        var a = De(ConPartida(19_200m, 31), "A13").Single();
        a.Clave.ShouldBe("A13");
        a.Nivel.ShouldBe(NivelAlerta.Amarilla);
        a.Detalle.ShouldContain("$19.200 a favor del conductor");
        De(ConPartida(-5_000m, 45), "A13").Single().Detalle.ShouldContain("$5.000 a favor de la empresa");
    }

    [Fact]
    public void A13_DentroDelPlazoSaldadoOSinAprobar_NoDispara()
    {
        De(ConPartida(19_200m, 30), "A13").ShouldBeEmpty();  // 30 días exactos: todavía no
        De(ConPartida(0m, 90), "A13").ShouldBeEmpty();       // saldado
        De(Contexto(), "A13").ShouldBeEmpty();               // sin aprobar
    }

    [Fact]
    public void A13_ElHashNoCambiaConLosDias() =>
        De(ConPartida(19_200m, 31), "A13").Single().ValoresHash.ShouldBe(
            De(Contexto() with { Hoy = new DateOnly(2026, 7, 10), Partida = new PartidaParaAlertas(19_200m, new DateOnly(2026, 5, 25)) }, "A13").Single().ValoresHash);

    // ------------------------------------------------------------ A06 con las fechas de la fase 2, A16 y A17 (bloque 2c)

    [Theory]
    [InlineData("2026-11-01", "2026-11-04", "2026-11-01", false)]
    [InlineData("2026-11-01", "2026-11-04", "2026-10-31", false)] // un día antes: tolerancia
    [InlineData("2026-11-01", "2026-11-04", "2026-10-30", true)]
    [InlineData("2026-11-01", "2026-11-04", "2026-11-05", false)] // un día después: tolerancia
    [InlineData("2026-11-01", "2026-11-04", "2026-11-06", true)]
    [InlineData("2026-11-01", null, "2026-11-29", false)]         // abierto: hasta hoy
    [InlineData("2026-11-01", null, "2026-11-30", false)]         // mañana: tolerancia
    [InlineData("2026-11-01", null, "2026-12-01", true)]
    public void A06_FechasDeLaFase2(string inicio, string? fin, string fecha, bool fuera)
    {
        var c = new ContextoAlertas(1, ModoLiquidacion.Soportes, DateOnly.Parse(inicio), fin is null ? null : DateOnly.Parse(fin), new DateOnly(2026, 11, 29),
            ConciliacionViaje.Calcular(new EntradaConciliacion([], [], [], [], 0m, 0.10m, RedondeoPorcentaje.Abajo)), 0m,
            [Soporte(5, fecha: DateOnly.Parse(fecha))], new ReglasAlertas(50_000m));
        De(c, "A06").Count.ShouldBe(fuera ? 1 : 0);
    }

    [Fact]
    public void A16_ValorDistintoDelLeido_Amarilla()
    {
        var a = De(ConEmpresa(Factura(20, leido: 58_000m) with { ValorConductor = 60_000m }), "A16").Single();
        a.Clave.ShouldBe("A16:soporte:20");
        a.Nivel.ShouldBe(NivelAlerta.Amarilla);
        a.Detalle.ShouldBe("Soporte #20: el conductor escribió $60.000 y se leyó $58.000.");
        De(ConEmpresa(Factura(20, leido: 59_000m) with { ValorConductor = 60_000m }), "A16").ShouldBeEmpty(); // $1.000: tolerancia
        De(ConEmpresa(Factura(20) with { ValorConductor = 60_000m }), "A16").ShouldBeEmpty();               // sin lectura
    }

    [Fact]
    public void A17_LecturaFallida_Amarilla()
    {
        var a = De(ConEmpresa(Factura(20) with { LecturaFallida = true }), "A17").Single();
        a.Clave.ShouldBe("A17:soporte:20");
        a.Nivel.ShouldBe(NivelAlerta.Amarilla);
        De(ConEmpresa(Factura(20)), "A17").ShouldBeEmpty();
    }

    // ------------------------------------------------------------ A18 (cargado por la oficina)

    [Fact]
    public void A18_SoporteCargadoPorLaOficina_AmarillaConCanalQuienYCuando()
    {
        var carga = new CargaDeOficina(CanalRecepcion.WhatsApp, "REVISORA DE PRUEBA", new DateTime(2026, 6, 15, 19, 30, 0, DateTimeKind.Utc));
        var a = De(Contexto(soportes: [Soporte(30) with { Carga = carga }]), "A18").ShouldHaveSingleItem();
        a.Clave.ShouldBe("A18:soporte:30");
        a.Nivel.ShouldBe(NivelAlerta.Amarilla);
        a.SoporteId.ShouldBe(30);
        a.Detalle.ShouldContain("WhatsApp");
        a.Detalle.ShouldContain("REVISORA DE PRUEBA");
        a.Detalle.ShouldContain("15/06/2026"); // hora de Colombia: 2:30 p. m.
        De(Contexto(soportes: [Soporte(31)]), "A18").ShouldBeEmpty();
    }

    [Fact]
    public void A18_NoSeEvaluaEnModoPlanilla()
    {
        var carga = new CargaDeOficina(CanalRecepcion.Correspondencia, null, new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc));
        De(Contexto(modo: ModoLiquidacion.Planilla, soportes: [Soporte(32) with { Carga = carga }]), "A18").ShouldBeEmpty();
    }

    [Fact]
    public void SinFechaNiExif_ElSoporteDeLaOficinaNoDaAlertaDeFecha_YConFechaAproximadaFueraDelViajeSi()
    {
        var carga = new CargaDeOficina(CanalRecepcion.WhatsApp, null, new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc));
        De(Contexto(soportes: [Soporte(33) with { Carga = carga }]), "A06").ShouldBeEmpty();
        De(Contexto(soportes: [Soporte(34) with { Carga = carga, FechaAproximada = new DateOnly(2026, 6, 16) }]), "A06").ShouldBeEmpty();
        var a06 = De(Contexto(soportes: [Soporte(35) with { Carga = carga, FechaAproximada = new DateOnly(2026, 5, 1) }]), "A06").ShouldHaveSingleItem();
        a06.Detalle.ShouldContain("fecha aproximada que escribió la oficina");
        // La fecha leída de la factura manda sobre la aproximada.
        De(Contexto(soportes: [Soporte(36, fecha: new DateOnly(2026, 6, 14)) with { Carga = carga, FechaAproximada = new DateOnly(2026, 5, 1) }]), "A06").ShouldBeEmpty();
    }
}
