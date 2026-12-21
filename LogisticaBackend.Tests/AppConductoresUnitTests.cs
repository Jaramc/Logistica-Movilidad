using LogisticaBackend.Auth;
using LogisticaBackend.Configuration;
using Microsoft.Extensions.Options;
using Shouldly;

namespace LogisticaBackend.Tests;

/// <summary>Clave del conductor y código temporal de primer ingreso. Datos inventados.</summary>
public class AppConductoresUnitTests
{
    private static readonly PoliticaClaveConductor Politica = new(Options.Create(new SeguridadOptions()));
    private const string Cedula = "1023456789";
    private const string Nombre = "JUANA PEREZ GOMEZ";

    [Theory]
    [InlineData("Tractor de Juana 7")]
    [InlineData("mula roja 2024")]
    [InlineData("Carretera77Norte")]
    [InlineData("pino-verde-81")]
    public void ClaveBuena_NoTieneProblemas(string clave)
    {
        var politica = new PoliticaClaveConductor(Options.Create(new SeguridadOptions()));
        politica.Problemas(clave, Cedula, "PEDRO SUAREZ").ShouldBeEmpty();
    }

    [Theory]
    [InlineData("abc12", PoliticaClaveConductor.MensajeCorta)]
    [InlineData("x1023456789y", PoliticaClaveConductor.MensajeCedula)]
    [InlineData("ruta3104567890", PoliticaClaveConductor.MensajeDigitos)]
    [InlineData("camion11111", PoliticaClaveConductor.MensajeDigitos)]
    [InlineData("contraseña12", PoliticaClaveConductor.MensajeComun)]
    [InlineData("Colombia2026", PoliticaClaveConductor.MensajeComun)]
    [InlineData("conductor1", PoliticaClaveConductor.MensajeComun)]
    [InlineData("aaaaaaaa", PoliticaClaveConductor.MensajeComun)]
    [InlineData("12ab34cd", PoliticaClaveConductor.MensajeComun)]
    [InlineData("juanita perez9", PoliticaClaveConductor.MensajeNombre)]
    public void ClaveDebil_DiceQueCambiar(string clave, string mensaje)
    {
        Politica.Problemas(clave, Cedula, Nombre).ShouldContain(mensaje);
    }

    [Fact]
    public void CuatroNumerosSeguidos_SiSePermiten_CincoNo()
    {
        PoliticaClaveConductor.MasDigitosSeguidosQue("ruta2024norte", 4).ShouldBeFalse();
        PoliticaClaveConductor.MasDigitosSeguidosQue("ruta20245norte", 4).ShouldBeTrue();
        PoliticaClaveConductor.MasDigitosSeguidosQue("12a34b56", 4).ShouldBeFalse();
    }

    [Fact]
    public void Codigo_TieneOchoCaracteresSinAmbiguos_YCambiaCadaVez()
    {
        var codigos = Enumerable.Range(0, 200).Select(_ => CodigoTemporalConductor.Generar()).ToList();
        codigos.ShouldAllBe(c => c.Length == 8);
        codigos.SelectMany(c => c).Distinct().ShouldAllBe(c => CodigoTemporalConductor.Alfabeto.Contains(c));
        foreach (var ambiguo in "0O1Il5S2Z8B") CodigoTemporalConductor.Alfabeto.ShouldNotContain(ambiguo);
        codigos.Distinct().Count().ShouldBe(codigos.Count);
    }

    [Fact]
    public void Codigo_SeNormalizaComoLoEscribaElConductor()
    {
        CodigoTemporalConductor.Normalizar(" acde-fghj ").ShouldBe("ACDEFGHJ");
        CodigoTemporalConductor.PareceCodigo("acde-fghj").ShouldBeTrue();
        CodigoTemporalConductor.PareceCodigo("ACDEFGH0").ShouldBeFalse();
    }

    [Fact]
    public void RolConductor_NoEsUnRolDelPanel()
    {
        Roles.EsValido(Roles.Conductor).ShouldBeFalse();
        Roles.Todos.ShouldNotContain(Roles.Conductor);
        Roles.EnBaseDatos.ShouldContain(Roles.Conductor);
    }
}
