using FluentValidation;
using LogisticaBackend.Configuration;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Domain.Services;
using LogisticaBackend.DTOs;
using Microsoft.Extensions.Options;

namespace LogisticaBackend.Validators;

// Mensajes de la app del conductor: claros y de tú.

public class IngresarConductorDtoValidator : AbstractValidator<IngresarConductorDto>
{
    public IngresarConductorDtoValidator()
    {
        RuleFor(x => x.Cedula).NotEmpty().WithMessage("Escribe tu cédula.").MaximumLength(20).WithMessage("Revisa tu cédula.");
        RuleFor(x => x.Clave).NotEmpty().WithMessage("Escribe tu clave.").MaximumLength(128).WithMessage("Revisa tu clave.");
    }
}

public class CambiarClaveConductorDtoValidator : AbstractValidator<CambiarClaveConductorDto>
{
    public CambiarClaveConductorDtoValidator()
    {
        RuleFor(x => x.ClaveNueva).NotEmpty().WithMessage("Escribe tu clave nueva.");
        RuleFor(x => x.ClaveActual).MaximumLength(128);
    }
}

public class AceptarConsentimientoDtoValidator : AbstractValidator<AceptarConsentimientoDto>
{
    public AceptarConsentimientoDtoValidator()
    {
        RuleFor(x => x.Version).NotEmpty().WithMessage("Falta la versión del texto que aceptaste.").MaximumLength(20);
    }
}

public class AbrirViajeConductorDtoValidator : AbstractValidator<AbrirViajeConductorDto>
{
    public AbrirViajeConductorDtoValidator(IOptions<LiquidacionesOptions> opciones)
    {
        var tope = opciones.Value.TopeValorMonetario;
        RuleFor(x => x.Placa).NotEmpty().WithMessage("Elige la placa.").MaximumLength(10).WithMessage("Elige la placa.");
        RuleFor(x => x.Origen!).NotEmpty().WithMessage("Escribe el origen.").TextoVisibleObligatorio("Escribe el origen.")
            .MaximumLength(100).WithMessage("El origen puede tener hasta 100 letras.");
        RuleFor(x => x.Destino!).NotEmpty().WithMessage("Escribe el destino.").TextoVisibleObligatorio("Escribe el destino.")
            .MaximumLength(100).WithMessage("El destino puede tener hasta 100 letras.");
        RuleFor(x => x.Cliente!).NotEmpty().WithMessage("Escribe el cliente.").TextoVisibleObligatorio("Escribe el cliente.")
            .MaximumLength(150).WithMessage("El cliente puede tener hasta 150 letras.");
        RuleFor(x => x.Flete).NotNull().WithMessage("Escribe el flete.")
            .InclusiveBetween(1m, tope).WithMessage($"El flete debe estar entre $1 y ${tope:N0}.");
        RuleFor(x => x.Anticipo).InclusiveBetween(0m, tope).When(x => x.Anticipo is not null)
            .WithMessage($"El anticipo debe estar entre $0 y ${tope:N0}.");
        RuleFor(x => x.Manifiesto).MaximumLength(50).WithMessage("El manifiesto puede tener hasta 50 caracteres.");
    }
}

public class SoporteConductorFormValidator : AbstractValidator<SoporteConductorForm>
{
    public SoporteConductorFormValidator(IOptions<LiquidacionesOptions> opciones)
    {
        var tope = opciones.Value.TopeValorMonetario;
        RuleFor(x => x.Tipo).Must(t => ReglasComunes.EsNombreDe<TipoSoporte>(t)).WithMessage("Elige qué papel te dieron.");
        RuleFor(x => x.Categoria).NotEmpty().WithMessage("Elige el tipo de gasto.").MaximumLength(60);
        RuleFor(x => x.Valor).NotNull().WithMessage("Escribe el valor.")
            .InclusiveBetween(1m, tope).WithMessage($"El valor debe estar entre $1 y ${tope:N0}.");
        RuleFor(x => x.NombreVendedor).MaximumLength(150).WithMessage("El nombre puede tener hasta 150 letras.");
        RuleFor(x => x.DocumentoVendedor).MaximumLength(30).WithMessage("La cédula o el NIT puede tener hasta 30 caracteres.");
        RuleFor(x => x.CelularVendedor).MaximumLength(20).WithMessage("El celular puede tener hasta 20 números.");
        RuleFor(x => x.Nota).MaximumLength(500).WithMessage("La nota puede tener hasta 500 letras.");
    }
}

public class CerrarViajeConductorDtoValidator : AbstractValidator<CerrarViajeConductorDto>
{
    public CerrarViajeConductorDtoValidator(TimeProvider reloj)
    {
        RuleFor(x => x.FechaFin).Must(f => f is null || f <= DateOnly.FromDateTime(reloj.GetUtcNow().UtcDateTime.AddHours(-5)))
            .WithMessage("La fecha de llegada no puede ser futura.");
    }
}

public class CrearReporteConductorDtoValidator : AbstractValidator<CrearReporteConductorDto>
{
    public CrearReporteConductorDtoValidator(IOptions<LiquidacionesOptions> opciones)
    {
        var tope = opciones.Value.TopeValorMonetario;
        RuleFor(x => x.Tipo).Must(t => ReglasComunes.EsNombreDe<TipoReporteConductor>(t)).WithMessage("Elige el tipo de novedad.");
        RuleFor(x => x.Valor).InclusiveBetween(0m, tope).When(x => x.Valor is not null)
            .WithMessage($"El valor debe estar entre $0 y ${tope:N0}.");
        RuleFor(x => x.Nota).NotEmpty().WithMessage("Cuéntanos qué pasó.").MaximumLength(500).WithMessage("La nota puede tener hasta 500 letras.");
    }
}
