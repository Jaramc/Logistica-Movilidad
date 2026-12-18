using FluentValidation;
using LogisticaBackend.DTOs;
using LogisticaBackend.Services.Movi;

namespace LogisticaBackend.Validators;

public class ConversacionMoviDtoValidator : AbstractValidator<ConversacionMoviDto>
{
    public ConversacionMoviDtoValidator()
    {
        RuleFor(x => x.Mensajes).NotNull().NotEmpty().WithMessage("Escriba un mensaje.")
            .Must(m => m.Count <= LimitesMovi.MaximoMensajes)
            .WithMessage($"La conversación es muy larga: empiece una nueva (máximo {LimitesMovi.MaximoMensajes} mensajes).")
            .Must(m => m.Count > 0 && m[^1]?.Rol == "usuario").WithMessage("El último mensaje debe ser suyo.");
        RuleForEach(x => x.Mensajes).ChildRules(m =>
        {
            m.RuleFor(x => x.Rol).Must(r => r is "usuario" or "movi").WithMessage("Rol de mensaje no válido.");
            m.RuleFor(x => x.Texto).TextoVisibleObligatorio("Los mensajes no pueden estar vacíos.")
                .MaximumLength(LimitesMovi.MaximoCaracteresMensaje)
                .WithMessage($"Cada mensaje puede tener hasta {LimitesMovi.MaximoCaracteresMensaje} caracteres.");
        });
    }
}
