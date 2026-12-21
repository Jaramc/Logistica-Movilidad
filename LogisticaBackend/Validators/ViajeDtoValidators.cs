using FluentValidation;
using Microsoft.Extensions.Options;
using LogisticaBackend.Configuration;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.DTOs;

namespace LogisticaBackend.Validators;

public class AbrirViajeDtoValidator : AbstractValidator<AbrirViajeDto>
{
    public AbrirViajeDtoValidator(IOptions<LiquidacionesOptions> opciones, TimeProvider reloj)
    {
        var tope = opciones.Value.TopeValorMonetario;
        RuleFor(x => x.ConductorId).GreaterThan(0).WithMessage("Debe elegir un conductor.");
        RuleFor(x => x.VehiculoId).GreaterThan(0).WithMessage("Debe elegir un vehículo.");
        // WithMessage en cada regla: si solo va al final, un campo vacío recibe el mensaje por defecto en inglés.
        const string origen = "El origen es obligatorio (máximo 100 caracteres).";
        const string destino = "El destino es obligatorio (máximo 100 caracteres).";
        const string cliente = "El cliente es obligatorio (máximo 150 caracteres).";
        RuleFor(x => x.Origen).NotEmpty().WithMessage(origen).TextoVisibleObligatorio(origen).MaximumLength(100).WithMessage(origen);
        RuleFor(x => x.Destino).NotEmpty().WithMessage(destino).TextoVisibleObligatorio(destino).MaximumLength(100).WithMessage(destino);
        RuleFor(x => x.Cliente).NotEmpty().WithMessage(cliente).TextoVisibleObligatorio(cliente).MaximumLength(150).WithMessage(cliente);
        RuleFor(x => x.Manifiesto).MaximumLength(50);
        RuleFor(x => x.Flete).InclusiveBetween(0m, tope).WithMessage($"El flete debe estar entre 0 y {tope:N0}.");
        RuleFor(x => x.FechaInicio).Must(f => f <= DateOnly.FromDateTime(reloj.GetUtcNow().UtcDateTime))
            .WithMessage("La fecha de inicio no puede ser futura.")
            .GreaterThanOrEqualTo(ReglasComunes.FechaMinima)
            .WithMessage($"La fecha de inicio no puede ser anterior al {ReglasComunes.FechaMinima:dd/MM/yyyy}.");
        RuleFor(x => x.ModoLiquidacion).Must(m => string.IsNullOrWhiteSpace(m) || ReglasComunes.EsNombreDe<ModoLiquidacion>(m))
            .WithMessage("La forma de liquidar debe ser Planilla o Soportes.");
        RuleFor(x => x.Anticipo!.Value).MontoPositivo(tope).When(x => x.Anticipo is not null).OverridePropertyName("anticipo");
        RuleFor(x => x.MedioAnticipo).Must(m => string.IsNullOrWhiteSpace(m) || ReglasComunes.EsNombreDe<MedioTraslado>(m))
            .WithMessage("El medio del anticipo debe ser Transferencia, Efectivo o Giro.");
    }
}

public class LiquidarConSoportesDtoValidator : AbstractValidator<LiquidarConSoportesDto>
{
    public LiquidarConSoportesDtoValidator()
    {
        RuleFor(x => x.Motivo).MaximumLength(300).WithMessage("El motivo puede tener hasta 300 caracteres.");
    }
}

public class RegistrarTrasladoDtoValidator : AbstractValidator<RegistrarTrasladoDto>
{
    public RegistrarTrasladoDtoValidator(IOptions<LiquidacionesOptions> opciones, TimeProvider reloj)
    {
        var tope = opciones.Value.TopeValorMonetario;
        RuleFor(x => x.Valor).MontoPositivo(tope);
        RuleFor(x => x.Medio).Must(ReglasComunes.EsNombreDe<MedioTraslado>).WithMessage("El medio debe ser Transferencia, Efectivo o Giro.");
        RuleFor(x => x.Fecha).Must(f => f <= DateOnly.FromDateTime(reloj.GetUtcNow().UtcDateTime))
            .WithMessage("La fecha no puede ser futura.")
            .GreaterThanOrEqualTo(ReglasComunes.FechaMinima)
            .WithMessage($"La fecha no puede ser anterior al {ReglasComunes.FechaMinima:dd/MM/yyyy}.");
        RuleFor(x => x.Nota).MaximumLength(200);
    }
}

public class ConsultaViajesDtoValidator : AbstractValidator<ConsultaViajesDto>
{
    public ConsultaViajesDtoValidator()
    {
        RuleFor(x => x.Pagina).PaginaValida();
        RuleFor(x => x.Tamano).InclusiveBetween(1, ConsultaViajesDto.TamanoMaximo)
            .WithMessage($"El tamaño de página debe estar entre 1 y {ConsultaViajesDto.TamanoMaximo}.");
        RuleFor(x => x.Desde).FechaDeFiltro();
        RuleFor(x => x.Hasta).FechaDeFiltro();
        RuleFor(x => x.Estado).Must(e => string.IsNullOrWhiteSpace(e) || ReglasComunes.EsNombreDe<EstadoViaje>(e))
            .WithMessage("El estado debe ser Abierto, EnRevision, Aprobado o Saldado.");
        RuleFor(x => x.Semaforo).Must(s => string.IsNullOrWhiteSpace(s) || ReglasComunes.EsNombreDe<Semaforo>(s))
            .WithMessage("El semáforo debe ser Verde, Amarillo o Rojo.");
        RuleFor(x => x.Hasta).Must((dto, hasta) => dto.Desde is null || hasta is null || hasta >= dto.Desde)
            .WithMessage("La fecha final debe ser igual o posterior a la inicial.");
    }
}

public class RegistrarJustificacionDtoValidator : AbstractValidator<RegistrarJustificacionDto>
{
    public RegistrarJustificacionDtoValidator()
    {
        RuleFor(x => x.Categoria).NotEmpty()
            .Must(c => Domain.Services.ConceptoNormalizer.CategoriasCanonicas.Contains(c?.Trim().ToUpperInvariant()))
            .WithMessage("La categoría no es válida.");
        // El tope (la diferencia sin soporte de la categoría) se revisa en el controlador, con la conciliación.
        RuleFor(x => x.Valor).Must(v => decimal.Round(v, 2, MidpointRounding.AwayFromZero) > 0).WithMessage("El valor debe ser mayor que 0.")
            .Must(ReglasComunes.TieneMaximoDosDecimales).WithMessage("El valor admite máximo 2 decimales.");
        RuleFor(x => x.Texto).NotEmpty().WithMessage("La justificación es obligatoria.")
            .TextoVisibleObligatorio("La justificación es obligatoria.").MaximumLength(500);
    }
}

public class AnularJustificacionDtoValidator : AbstractValidator<AnularJustificacionDto>
{
    public AnularJustificacionDtoValidator()
    {
        RuleFor(x => x.Motivo).NotEmpty().WithMessage("El motivo de la anulación es obligatorio.").MaximumLength(500);
    }
}

public class DecidirAlertaDtoValidator : AbstractValidator<DecidirAlertaDto>
{
    public DecidirAlertaDtoValidator()
    {
        RuleFor(x => x.Decision).Must(d => d is "Aceptar" or "Rechazar").WithMessage("La decisión debe ser Aceptar o Rechazar.");
        RuleFor(x => x.Comentario).NotEmpty().WithMessage("El comentario es obligatorio.").MaximumLength(500);
    }
}

public class ReabrirViajeDtoValidator : AbstractValidator<ReabrirViajeDto>
{
    public const int MaximoMotivo = 200;

    public ReabrirViajeDtoValidator()
    {
        // Con el prefijo "Reversión del cierre del viaje #… (movimiento #…): " el motivo debe caber en los
        // 300 caracteres de movimientos_saldo.justificacion (H22).
        RuleFor(x => x.Motivo).MaximumLength(MaximoMotivo)
            .WithMessage($"El motivo no puede exceder {MaximoMotivo} caracteres.");
    }
}

public class AprobarViajeDtoValidator : AbstractValidator<AprobarViajeDto>
{
    public AprobarViajeDtoValidator()
    {
        RuleFor(x => x.Justificacion).MaximumLength(500);
    }
}
