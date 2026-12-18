using FluentValidation;
using Microsoft.Extensions.Options;
using LogisticaBackend.Configuration;
using LogisticaBackend.DTOs;

namespace LogisticaBackend.Validators;

public class CrearConductorDtoValidator : AbstractValidator<CrearConductorDto>
{
    public CrearConductorDtoValidator()
    {
        RuleFor(x => x.NombreCompleto).NotEmpty().WithMessage("El nombre es obligatorio.")
            .TextoVisibleObligatorio("El nombre es obligatorio.")
            .MaximumLength(150).WithMessage("El nombre no puede exceder 150 caracteres.");
        RuleFor(x => x.Cedula).NotEmpty().WithMessage("La cédula es obligatoria.")
            .Matches("^[0-9]{6,12}$").WithMessage("La cédula debe tener entre 6 y 12 dígitos, solo números.");
    }
}

public class ActualizarConductorDtoValidator : AbstractValidator<ActualizarConductorDto>
{
    public ActualizarConductorDtoValidator()
    {
        RuleFor(x => x.NombreCompleto).NotEmpty().WithMessage("El nombre es obligatorio.")
            .TextoVisibleObligatorio("El nombre es obligatorio.")
            .MaximumLength(150).WithMessage("El nombre no puede exceder 150 caracteres.");
    }
}

public class VincularCuentaMicrosoftDtoValidator : AbstractValidator<VincularCuentaMicrosoftDto>
{
    public VincularCuentaMicrosoftDtoValidator()
    {
        RuleFor(x => x).Must(x => (x.EntraObjectId is null) == string.IsNullOrWhiteSpace(x.CuentaMicrosoft))
            .WithName("cuentaMicrosoft")
            .WithMessage("El id de objeto y la cuenta van juntos: los dos para vincular o ninguno para desvincular.");
        RuleFor(x => x.EntraObjectId).NotEqual(Guid.Empty).When(x => x.EntraObjectId is not null)
            .WithMessage("El id de objeto de Entra no es válido.");
        RuleFor(x => x.CuentaMicrosoft!)
            .MaximumLength(200).WithMessage("La cuenta no puede exceder 200 caracteres.")
            // Acepta espacios en los extremos: el controlador los recorta antes de guardar.
            .Matches(@"^\s*[^@\s]+@[^@\s]+\.[^@\s]+\s*$").WithMessage("La cuenta debe ser un UPN, por ejemplo conductor1@ejemplo.com.")
            .When(x => !string.IsNullOrWhiteSpace(x.CuentaMicrosoft));
    }
}

public class SaldoInicialDtoValidator : AbstractValidator<SaldoInicialDto>
{
    public SaldoInicialDtoValidator(IOptions<LiquidacionesOptions> opciones, TimeProvider reloj)
    {
        var tope = opciones.Value.TopeSaldo;
        RuleFor(x => x.Valor).InclusiveBetween(-tope, tope).WithMessage($"El saldo inicial debe estar entre ±{tope:N0}.")
            .Must(ReglasComunes.TieneMaximoDosDecimales).WithMessage("El valor admite máximo 2 decimales.");
        RuleFor(x => x.FechaCorte).FechaContable(reloj, "La fecha de corte");
        RuleFor(x => x.Justificacion).NotEmpty().WithMessage("La justificación es obligatoria.")
            .MaximumLength(300).WithMessage("La justificación no puede exceder 300 caracteres.");
    }
}

public class RegistrarPagoDtoValidator : AbstractValidator<RegistrarPagoDto>
{
    public RegistrarPagoDtoValidator(IOptions<LiquidacionesOptions> opciones, TimeProvider reloj)
    {
        var tope = opciones.Value.TopeValorMonetario;
        RuleFor(x => x.Tipo).Must(t => t is "DescuentoNomina" or "PagoEmpresa")
            .WithMessage("El tipo debe ser DescuentoNomina o PagoEmpresa.");
        RuleFor(x => x.Valor).MontoPositivo(tope);
        RuleFor(x => x.Fecha).FechaContable(reloj, "La fecha del pago");
        RuleFor(x => x.Quincena).MaximumLength(20);
        RuleFor(x => x.Medio).MaximumLength(30);
        RuleFor(x => x.Nota).MaximumLength(200);
    }
}

public class RegistrarAjusteDtoValidator : AbstractValidator<RegistrarAjusteDto>
{
    public RegistrarAjusteDtoValidator(IOptions<LiquidacionesOptions> opciones)
    {
        var tope = opciones.Value.TopeSaldo;
        RuleFor(x => x.Valor).InclusiveBetween(-tope, tope).WithMessage($"El ajuste debe estar entre ±{tope:N0}.")
            .Must(v => decimal.Round(v, 2, MidpointRounding.AwayFromZero) != 0).WithMessage("El ajuste no puede ser 0.")
            .Must(ReglasComunes.TieneMaximoDosDecimales).WithMessage("El valor admite máximo 2 decimales.");
        RuleFor(x => x.Justificacion).NotEmpty().WithMessage("La justificación es obligatoria.")
            .MaximumLength(300).WithMessage("La justificación no puede exceder 300 caracteres.");
    }
}

public class CrearVehiculoDtoValidator : AbstractValidator<CrearVehiculoDto>
{
    public CrearVehiculoDtoValidator()
    {
        RuleFor(x => x.Placa).NotEmpty().WithMessage("La placa es obligatoria.")
            .Must(p => Domain.Services.Placa.EsValida(p)).WithMessage("La placa debe tener 3 letras y 3 números (p. ej. HCN640).");
        RuleFor(x => x.Tipo).MaximumLength(30).WithMessage("El tipo no puede exceder 30 caracteres.");
    }
}
