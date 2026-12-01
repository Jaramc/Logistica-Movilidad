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
    [InlineData(NivelAlerta.Roja, EstadoAlerta.Rechazada, Semaforo.Verde)]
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
}
