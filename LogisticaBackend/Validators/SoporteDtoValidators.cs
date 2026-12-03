using FluentValidation;
using LogisticaBackend.Configuration;
using LogisticaBackend.DTOs;
using Microsoft.Extensions.Options;

namespace LogisticaBackend.Validators;

public class AceptarSoporteDtoValidator : AbstractValidator<AceptarSoporteDto>
{
    public AceptarSoporteDtoValidator(IOptions<LiquidacionesOptions> opciones)
    {
        var tope = opciones.Value.TopeValorMonetario;
        RuleFor(x => x.ValorAceptado!.Value).InclusiveBetween(0m, tope).When(x => x.ValorAceptado is not null)
            .WithName("valorAceptado").WithMessage($"El valor aceptado debe estar entre 0 y {tope:N0}.");
        RuleFor(x => x.Justificacion).MaximumLength(300).WithMessage("La justificación no puede exceder 300 caracteres.");
        RuleFor(x => x.Categoria)
            .Must(c => Domain.Services.ConceptoNormalizer.CategoriasCanonicas.Contains(c!.Trim().ToUpperInvariant()))
            .When(x => !string.IsNullOrWhiteSpace(x.Categoria))
            .WithMessage("La categoría no es válida.");
    }
}

public class RechazarSoporteDtoValidator : AbstractValidator<RechazarSoporteDto>
{
    public RechazarSoporteDtoValidator()
    {
        const string mensaje = "El motivo del rechazo es obligatorio (máximo 300 caracteres).";
        RuleFor(x => x.Motivo).NotEmpty().WithMessage(mensaje).MaximumLength(300).WithMessage(mensaje);
    }
}

public class LiberarElementoDtoValidator : AbstractValidator<LiberarElementoDto>
{
    public LiberarElementoDtoValidator()
    {
        const string mensaje = "El comentario es obligatorio (máximo 500 caracteres).";
        RuleFor(x => x.Comentario).NotEmpty().WithMessage(mensaje).MaximumLength(500).WithMessage(mensaje);
    }
}

public class ResponderReporteDtoValidator : AbstractValidator<ResponderReporteDto>
{
    public ResponderReporteDtoValidator()
    {
        const string mensaje = "La respuesta es obligatoria (máximo 500 caracteres).";
        RuleFor(x => x.Respuesta).NotEmpty().WithMessage(mensaje).MaximumLength(500).WithMessage(mensaje);
    }
}
