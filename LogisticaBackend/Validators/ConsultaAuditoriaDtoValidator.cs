using FluentValidation;
using LogisticaBackend.DTOs;

namespace LogisticaBackend.Validators;

public class ConsultaAuditoriaDtoValidator : AbstractValidator<ConsultaAuditoriaDto>
{
    public ConsultaAuditoriaDtoValidator()
    {
        RuleFor(x => x.Pagina).PaginaValida();
        RuleFor(x => x.Desde).FechaDeFiltro();
        RuleFor(x => x.Hasta).FechaDeFiltro();
        RuleFor(x => x.Tamano).InclusiveBetween(1, 100).WithMessage("El tamaño de página debe estar entre 1 y 100.");
        RuleFor(x => x.Accion).MaximumLength(50).WithMessage("La acción no puede exceder 50 caracteres.");
        RuleFor(x => x.Entidad).MaximumLength(50).WithMessage("La entidad no puede exceder 50 caracteres.");
        RuleFor(x => x.EntidadId).MaximumLength(64).WithMessage("El id de la entidad no puede exceder 64 caracteres.");
        RuleFor(x => x.Hasta)
            .Must((dto, hasta) => dto.Desde is null || hasta is null || hasta >= dto.Desde)
            .WithMessage("La fecha final debe ser igual o posterior a la inicial.");
    }
}
