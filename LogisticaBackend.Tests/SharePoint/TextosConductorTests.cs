using LogisticaBackend.Domain.Entities;
using LogisticaBackend.SharePoint.Sincronizacion;
using Shouldly;

namespace LogisticaBackend.Tests.SharePoint;

using Soporte = LogisticaBackend.Domain.Entities.Soporte;

/// <summary>Bloque 7 de la fase 2: textos que se publican en los elementos del conductor.</summary>
public class TextosConductorTests
{
    [Theory]
    [InlineData(5_700, "La empresa te debe $5.700")]
    [InlineData(-12_000, "Debes $12.000")]
    [InlineData(0, "Estás a paz y salvo")]
    [InlineData(1_234_567, "La empresa te debe $1.234.567")]
    public void SaldoTexto(decimal saldo, string esperado) => TextosConductor.SaldoTexto(saldo).ShouldBe(esperado);

    [Fact]
    public void LineaTraslado_FechaValorMedio() =>
        TextosConductor.LineaTraslado(new Traslado { Fecha = new DateOnly(2026, 11, 2), Valor = 500_000m, Medio = MedioTraslado.Transferencia })
            .ShouldBe("02/11/2026 · $500.000 · Transferencia");

    [Fact]
    public void LineaMovimiento_ConSignoYSaldoResultante()
    {
        TextosConductor.LineaMovimiento(new MovimientoSaldo
        {
            FechaCorte = new DateOnly(2026, 11, 28), Tipo = TipoMovimientoSaldo.CierreViaje, Valor = 5_700m, SaldoResultante = 5_700m,
        }).ShouldBe("28/11/2026 · Cierre de viaje · +$5.700 · saldo: La empresa te debe $5.700");

        TextosConductor.LineaMovimiento(new MovimientoSaldo
        {
            FechaCorte = new DateOnly(2026, 11, 29), Tipo = TipoMovimientoSaldo.PagoEmpresa, Valor = -5_700m, SaldoResultante = 0m,
        }).ShouldBe("29/11/2026 · Pago de la empresa · −$5.700 · saldo: Estás a paz y salvo");
    }

    [Fact]
    public void ProveedorLeido_NombreYNitConDv()
    {
        TextosConductor.ProveedorLeido(new Soporte { NombreProveedor = "PEAJE DE PRUEBA", NitProveedor = "800197268", DvProveedor = "4" })
            .ShouldBe("PEAJE DE PRUEBA · NIT 800197268-4");
        TextosConductor.ProveedorLeido(new Soporte { NitProveedor = "900123456" }).ShouldBe("NIT 900123456");
        TextosConductor.ProveedorLeido(new Soporte { NombreProveedor = "TIENDA" }).ShouldBe("TIENDA");
        TextosConductor.ProveedorLeido(new Soporte()).ShouldBeNull();
    }

    [Fact]
    public void SaldoEstimado_SumaAceptadosYLeidosYRestaTraslados()
    {
        var soportes = new[]
        {
            new Soporte { Estado = EstadoSoporte.Aceptado, ValorLeido = 10_000m, ValorAceptado = 9_000m }, // cuenta el aceptado
            new Soporte { Estado = EstadoSoporte.Leido, ValorLeido = 18_700m },
            new Soporte { Estado = EstadoSoporte.Leido, ValorLeido = null },                               // informal sin lectura
            new Soporte { Estado = EstadoSoporte.Rechazado, ValorLeido = 50_000m, MotivoRechazo = "x" },  // no cuenta
            new Soporte { Estado = EstadoSoporte.Recibido, ValorConductor = 70_000m },                    // aún sin leer
        };
        var traslados = new[] { new Traslado { Valor = 20_000m }, new Traslado { Valor = 5_000m } };

        TextosConductor.SaldoEstimado(soportes, traslados).ShouldBe(9_000m + 18_700m - 25_000m);
    }

    [Theory]
    [InlineData(EstadoViaje.Abierto, "Viaje abierto.")]
    [InlineData(EstadoViaje.EnRevision, "Tu viaje está en revisión por la administración.")]
    [InlineData(EstadoViaje.Saldado, "Viaje saldado.")]
    public void MensajeViaje(EstadoViaje estado, string comienzo) =>
        TextosConductor.MensajeViaje(new Viaje { Estado = estado }).ShouldStartWith(comienzo);

    [Fact]
    public void MensajeViaje_AprobadoConSaldo() =>
        TextosConductor.MensajeViaje(new Viaje { Estado = EstadoViaje.Aprobado, SaldoViaje = -12_000m })
            .ShouldBe("Viaje aprobado. Saldo del viaje: Debes $12.000.");

    [Fact]
    public void HashValor_NoDependeDeLaEscalaNiDelTipoNumerico()
    {
        PublicadorSharePoint.HashValor(18_700).ShouldBe(PublicadorSharePoint.HashValor(18_700.00m));
        PublicadorSharePoint.HashValor(18_700.0).ShouldBe(PublicadorSharePoint.HashValor(18_700m));
        PublicadorSharePoint.HashValor(null).ShouldNotBe(PublicadorSharePoint.HashValor(""));
        PublicadorSharePoint.HashValor("a").ShouldNotBe(PublicadorSharePoint.HashValor("b"));
    }
}
