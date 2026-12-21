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

/// <summary>Reglas de lo que escribe la oficina al cargar o corregir un soporte.</summary>
public abstract class ReglasCargaSoporte<T> : AbstractValidator<T> where T : IDatosCargaSoporte
{
    protected ReglasCargaSoporte(IOptions<LiquidacionesOptions> opciones, TimeProvider reloj)
    {
        var tope = opciones.Value.TopeValorMonetario;
        const string tipo = "Elija el tipo de soporte.";
        RuleFor(x => x.Tipo).NotEmpty().WithMessage(tipo).Must(ReglasComunes.EsNombreDe<Domain.Entities.TipoSoporte>).WithMessage(tipo);
        RuleFor(x => x.Categoria)
            .Must(c => Domain.Services.ConceptoNormalizer.CategoriasCanonicas.Contains(c!.Trim().ToUpperInvariant()))
            .When(x => !string.IsNullOrWhiteSpace(x.Categoria))
            .WithMessage("La categoría no es válida.");
        var valor = $"Escriba el valor que declaró el conductor, entre 0 y {tope:N0}.";
        RuleFor(x => x.ValorDeclarado).NotNull().WithMessage(valor);
        RuleFor(x => x.ValorDeclarado!.Value).InclusiveBetween(0m, tope).WithMessage(valor)
            .Must(ReglasComunes.TieneMaximoDosDecimales).WithMessage("El valor admite máximo 2 decimales.")
            .When(x => x.ValorDeclarado is not null).OverridePropertyName(nameof(IDatosCargaSoporte.ValorDeclarado));
        RuleFor(x => x.FechaAproximada!.Value)
            .Must(f => f <= DateOnly.FromDateTime(reloj.GetUtcNow().UtcDateTime)).WithMessage("La fecha del gasto no puede ser futura.")
            .GreaterThanOrEqualTo(ReglasComunes.FechaMinima)
            .WithMessage($"La fecha del gasto no puede ser anterior al {ReglasComunes.FechaMinima:dd/MM/yyyy}.")
            .When(x => x.FechaAproximada is not null).OverridePropertyName(nameof(IDatosCargaSoporte.FechaAproximada));
        const string canal = "Elija cómo llegó el soporte: WhatsApp, Correspondencia, Correo u Otro.";
        RuleFor(x => x.Canal).NotEmpty().WithMessage(canal).Must(ReglasComunes.EsNombreDe<Domain.Entities.CanalRecepcion>).WithMessage(canal);
        RuleFor(x => x.Nota).MaximumLength(300).WithMessage("La nota puede tener hasta 300 caracteres.");
        RuleFor(x => x.NombreVendedor).MaximumLength(150).WithMessage("El nombre de quien cobró puede tener hasta 150 caracteres.");
        RuleFor(x => x.DocumentoVendedor).MaximumLength(30).WithMessage("La cédula o NIT de quien cobró puede tener hasta 30 caracteres.");
        RuleFor(x => x.CelularVendedor).MaximumLength(20).WithMessage("El celular de quien cobró puede tener hasta 20 caracteres.");
    }
}

public sealed class CargaSoporteFormValidator(IOptions<LiquidacionesOptions> opciones, TimeProvider reloj)
    : ReglasCargaSoporte<CargaSoporteForm>(opciones, reloj);

public sealed class EditarCargaSoporteDtoValidator(IOptions<LiquidacionesOptions> opciones, TimeProvider reloj)
    : ReglasCargaSoporte<EditarCargaSoporteDto>(opciones, reloj);
