using LogisticaBackend.Domain.Services;
using Shouldly;

namespace LogisticaBackend.Tests;

/// <summary>H04: reglas de las fechas de la planilla, compartidas por el guardado, el borrador de la app y la aprobación.</summary>
public class FechasPlanillaTests
{
    private static readonly DateOnly InicioViaje = new(2026, 11, 1);
    private static readonly DateOnly Hoy = new(2026, 11, 13);

    [Fact]
    public void FechasQueCabenEnElViaje_SinErrores() =>
        FechasPlanilla.Validar(new(2026, 11, 1), new(2026, 11, 13), InicioViaje, Hoy, "aprobar").ShouldBeEmpty();

    [Fact]
    public void FinalAnteriorAlInicioDelViaje_NombraLasFechas() =>
        FechasPlanilla.Validar(new(2026, 6, 13), new(2026, 6, 19), InicioViaje, Hoy, "aprobar").ShouldHaveSingleItem()
            .ShouldBe(new FechasPlanilla.ErrorFecha("FechaFinal",
                "La fecha final de la planilla (19/06/2026) es anterior al inicio del viaje (01/11/2026). Corrígela antes de aprobar."));

    [Fact]
    public void FinalPosteriorAHoy_NombraLasFechas() =>
        FechasPlanilla.Validar(new(2026, 11, 1), new(2026, 11, 14), InicioViaje, Hoy, "aprobar").ShouldHaveSingleItem()
            .ShouldBe(new FechasPlanilla.ErrorFecha("FechaFinal",
                "La fecha final de la planilla (14/11/2026) es posterior a hoy (13/11/2026). Corrígela antes de aprobar."));

    [Fact]
    public void InicialPosteriorALaFinal_NombraLasFechas() =>
        FechasPlanilla.Validar(new(2026, 11, 6), new(2026, 11, 5), InicioViaje, Hoy, "aprobar").ShouldHaveSingleItem()
            .ShouldBe(new FechasPlanilla.ErrorFecha("FechaInicial",
                "La fecha inicial de la planilla (06/11/2026) es posterior a la fecha final (05/11/2026). Corrígela antes de aprobar."));

    [Theory]
    [InlineData(null, false)]
    [InlineData("2026-11-05", false)] // un día: se tolera
    [InlineData("2026-11-07", false)]
    [InlineData("2026-11-04", true)]
    [InlineData("2026-11-08", true)]
    public void FechaDeLaApp_AdvierteSoloSiDifiereEnMasDeUnDia(string? app, bool advierte) =>
        (FechasPlanilla.AdvertenciaFechaApp(app is null ? null : DateOnly.Parse(app), new DateOnly(2026, 11, 6)) is not null).ShouldBe(advierte);
}
