using LogisticaBackend.Domain.Services;
using LogisticaBackend.DTOs;
using LogisticaBackend.Validators;
using Shouldly;

namespace LogisticaBackend.Tests;

/// <summary>Bloque 2 de la fase 2: enmascarado del UPN y validación del vínculo con Microsoft 365.</summary>
public class CuentaMicrosoftUnitTests
{
    private readonly VincularCuentaMicrosoftDtoValidator _validador = new();

    [Theory]
    [InlineData("conductor1@ejemplo.com", "c•••••••••@ejemplo.com")]
    [InlineData("ab@ejemplo.com", "a•@ejemplo.com")]
    [InlineData("a@ejemplo.com", "•@ejemplo.com")]
    [InlineData("sinarroba", "s••••••••")]
    public void Enmascarado_DejaPrimeraLetraYDominio(string cuenta, string esperado) =>
        EnmascaradoCuenta.Aplicar(cuenta).ShouldBe(esperado);

    [Fact]
    public void Validador_AceptaVinculoCompleto() =>
        _validador.Validate(new VincularCuentaMicrosoftDto(Guid.NewGuid(), "conductor1@ejemplo.com")).IsValid.ShouldBeTrue();

    [Fact]
    public void Validador_AceptaDesvincular() =>
        _validador.Validate(new VincularCuentaMicrosoftDto(null, null)).IsValid.ShouldBeTrue();

    [Fact]
    public void Validador_RechazaIdSinCuenta() =>
        _validador.Validate(new VincularCuentaMicrosoftDto(Guid.NewGuid(), null)).IsValid.ShouldBeFalse();

    [Fact]
    public void Validador_RechazaCuentaSinId() =>
        _validador.Validate(new VincularCuentaMicrosoftDto(null, "conductor1@ejemplo.com")).IsValid.ShouldBeFalse();

    [Fact]
    public void Validador_RechazaGuidVacio() =>
        _validador.Validate(new VincularCuentaMicrosoftDto(Guid.Empty, "conductor1@ejemplo.com")).IsValid.ShouldBeFalse();

    [Theory]
    [InlineData("conductor1")]
    [InlineData("conductor 1@ejemplo.com")]
    [InlineData("conductor1@ejemplo")]
    public void Validador_RechazaCuentaQueNoEsUpn(string cuenta)
    {
        var resultado = _validador.Validate(new VincularCuentaMicrosoftDto(Guid.NewGuid(), cuenta));
        resultado.IsValid.ShouldBeFalse();
        resultado.Errors.ShouldHaveSingleItem().ErrorMessage
            .ShouldBe("La cuenta debe ser un UPN, por ejemplo conductor1@ejemplo.com.");
    }

    [Fact]
    public void Validador_AceptaUpnConEspaciosEnLosExtremos() =>
        _validador.Validate(new VincularCuentaMicrosoftDto(Guid.NewGuid(), "  conductor1@ejemplo.com ")).IsValid.ShouldBeTrue();
}
