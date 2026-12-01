using LogisticaBackend.Domain.Services;
using Shouldly;

namespace LogisticaBackend.Tests;

/// <summary>Fase 3, bloque 1: ConciliacionViaje (función pura).</summary>
public class ConciliacionViajeTests
{
    // El caso de junio en modo Soportes. Flete 6.976.800 → 697.680 → porcentaje 697.600 (10 %, a la centena hacia abajo, como la planilla real).
    // Declarado 2.869.200; soportado 2.121.600 + 697.600 = 2.819.200; traslados 2.800.000 → 19.200.
    // PARQUEO tiene 50.000 sin soporte.
    private static readonly RenglonDeclarado[] RenglonesJunio =
    [
        new("PORCENTAJE", 697_600m),
        new("PEAJES", 400_000m),
        new("ACPM", 1_500_000m),
        new("PARQUEO", 271_600m),
    ];

    private static readonly SoporteConciliado[] SoportesJunio =
    [
        new("PEAJES", 250_000m),
        new("PEAJES", 150_000m),
        new("ACPM", 1_500_000m),
        new("PARQUEO", 221_600m),
    ];

    private static EntradaConciliacion Junio(params JustificacionConciliada[] justificaciones) => new(
        RenglonesJunio, SoportesJunio, justificaciones, [1_500_000m, 1_300_000m],
        Flete: 6_976_800m, PorcentajeFlete: 0.10m, RedondeoPorcentaje: RedondeoPorcentaje.Abajo,
        TotalGastosEscrito: 2_869_200m, SaldoNuevoDeclarado: 69_200m);

    [Fact]
    public void Junio_SinJustificacion_SaldoCalculado19200()
    {
        var r = ConciliacionViaje.Calcular(Junio());

        r.TotalDeclarado.ShouldBe(2_869_200m);
        r.TotalSoportado.ShouldBe(2_121_600m);
        r.Porcentaje.ShouldBe(697_600m);
        r.TotalJustificado.ShouldBe(0m);
        r.Calculado.ShouldBe(2_819_200m);
        r.TotalTraslados.ShouldBe(2_800_000m);
        r.SaldoViajeCalculado.ShouldBe(19_200m);
        r.TotalGastosEscrito.ShouldBe(2_869_200m);
        r.SaldoNuevoDeclarado.ShouldBe(69_200m);

        var parqueo = r.Categorias.Single(c => c.Categoria == "PARQUEO");
        parqueo.ShouldBe(new CategoriaConciliada("PARQUEO", 271_600m, 221_600m, 0m, 50_000m, 0m, 50_000m));
        r.Categorias.Single(c => c.Categoria == "PORCENTAJE")
            .ShouldBe(new CategoriaConciliada("PORCENTAJE", 697_600m, 0m, 697_600m, 0m, 0m, 0m));
        r.Categorias.Single(c => c.Categoria == "PEAJES").Diferencia.ShouldBe(0m);
    }

    [Fact]
    public void Junio_ConJustificacionDe50000_SaldoCalculado69200()
    {
        var r = ConciliacionViaje.Calcular(Junio(new JustificacionConciliada("PARQUEO", 50_000m)));

        r.TotalJustificado.ShouldBe(50_000m);
        r.Calculado.ShouldBe(2_869_200m);
        r.SaldoViajeCalculado.ShouldBe(69_200m);
        var parqueo = r.Categorias.Single(c => c.Categoria == "PARQUEO");
        parqueo.Justificado.ShouldBe(50_000m);
        parqueo.Diferencia.ShouldBe(50_000m);
        parqueo.PorJustificar.ShouldBe(0m);
    }

    [Fact]
    public void Categorias_EnElOrdenDeLaPlanilla()
    {
        var r = ConciliacionViaje.Calcular(Junio());
        r.Categorias.Select(c => c.Categoria).ShouldBe(["PEAJES", "PORCENTAJE", "PARQUEO", "ACPM"]);
    }

    [Theory]
    [InlineData(6_976_800, 697_600)] // 697.680: la planilla real
    [InlineData(6_976_000, 697_600)]
    [InlineData(6_976_999, 697_600)] // 697.699,9
    [InlineData(6_977_000, 697_700)]
    [InlineData(0, 0)]
    public void Porcentaje_Abajo_ALaCentenaHaciaAbajo(decimal flete, decimal esperado) =>
        ConciliacionViaje.PorcentajePorRegla(flete, 0.10m, RedondeoPorcentaje.Abajo).ShouldBe(esperado);

    [Theory]
    [InlineData(6_976_800, 697_700)] // 697.680
    [InlineData(6_976_490, 697_600)] // 697.649
    [InlineData(6_976_500, 697_700)] // 697.650: la mitad sube
    [InlineData(0, 0)]
    public void Porcentaje_Cercano_ALaCentenaMasCercana(decimal flete, decimal esperado) =>
        ConciliacionViaje.PorcentajePorRegla(flete, 0.10m, RedondeoPorcentaje.Cercano).ShouldBe(esperado);

    [Fact]
    public void Junio_ConRedondeoCercano_ElPorcentajeSube100()
    {
        var r = ConciliacionViaje.Calcular(Junio() with { RedondeoPorcentaje = RedondeoPorcentaje.Cercano });
        r.Porcentaje.ShouldBe(697_700m);
        r.SaldoViajeCalculado.ShouldBe(19_300m);
    }

    [Fact]
    public void Porcentaje_UsaLaReglaConfigurada()
    {
        var r = ConciliacionViaje.Calcular(new EntradaConciliacion([], [], [], [], 1_000_000m, 0.12m, RedondeoPorcentaje.Abajo));
        r.Porcentaje.ShouldBe(120_000m);
        r.Calculado.ShouldBe(120_000m);
    }

    [Fact]
    public void Porcentaje_DistintoEnLaPlanilla_LaReglaMandaYQuedaLaDiferencia()
    {
        var r = ConciliacionViaje.Calcular(new EntradaConciliacion(
            [new("PORCENTAJE", 750_000m)], [], [], [], 6_976_800m, 0.10m, RedondeoPorcentaje.Abajo));

        r.Calculado.ShouldBe(697_600m);
        r.Categorias.Single().ShouldBe(new CategoriaConciliada("PORCENTAJE", 750_000m, 0m, 697_600m, 52_400m, 0m, 52_400m));
    }

    [Fact]
    public void CategoriaDelSoporte_SeNormaliza()
    {
        var r = ConciliacionViaje.Calcular(new EntradaConciliacion(
            [new("ACPM", 100_000m)], [new("acpm", 60_000m), new("combustible", 40_000m), new(null!, 5_000m)], [], [], 0m, 0.10m, RedondeoPorcentaje.Abajo));

        r.Categorias.Single(c => c.Categoria == "ACPM").Soportado.ShouldBe(100_000m);
        r.Categorias.Single(c => c.Categoria == "OTROS").Soportado.ShouldBe(5_000m);
        r.Categorias.ShouldNotContain(c => c.Categoria == "PORCENTAJE"); // sin flete ni renglón
    }

    [Fact]
    public void SoportadoMayorQueDeclarado_DiferenciaNegativaYNadaPorJustificar()
    {
        var r = ConciliacionViaje.Calcular(new EntradaConciliacion(
            [new("PEAJES", 100_000m)], [new("PEAJES", 130_000m)], [], [], 0m, 0.10m, RedondeoPorcentaje.Abajo));

        var peajes = r.Categorias.Single();
        peajes.Diferencia.ShouldBe(-30_000m);
        peajes.PorJustificar.ShouldBe(0m);
        r.Calculado.ShouldBe(130_000m); // el soporte manda
    }

    [Fact]
    public void SinPlanilla_DeclaradoEnCero()
    {
        var r = ConciliacionViaje.Calcular(new EntradaConciliacion([], [new("PEAJES", 18_700m)], [], [500_000m], 0m, 0.10m, RedondeoPorcentaje.Abajo));

        r.TotalDeclarado.ShouldBe(0m);
        r.TotalGastosEscrito.ShouldBeNull();
        r.SaldoViajeCalculado.ShouldBe(-481_300m); // el conductor le debe a la empresa
    }

    [Fact]
    public void MismaEntrada_MismoResultado()
    {
        var a = ConciliacionViaje.Calcular(Junio(new JustificacionConciliada("PARQUEO", 10_000m)));
        var b = ConciliacionViaje.Calcular(Junio(new JustificacionConciliada("PARQUEO", 10_000m)));
        a.Categorias.ShouldBe(b.Categorias);
        a.SaldoViajeCalculado.ShouldBe(b.SaldoViajeCalculado);
    }
}
