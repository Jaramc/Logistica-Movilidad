using LogisticaBackend.Domain.Entities;
using Microsoft.AspNetCore.Identity;

namespace LogisticaBackend.Auth;

/// <summary>
/// Reemplaza a <c>RequireUniqueEmail</c>. En el panel el correo es el nombre de usuario: obligatorio, válido y
/// único. Un conductor de la app web entra con su cédula (solo dígitos) y no tiene correo: con un correo, podría
/// intentar el login del panel.
/// </summary>
public sealed class UsuarioCorreoValidator : IUserValidator<Usuario>
{
    public static bool EsUsuarioConductor(Usuario usuario) => EsCedula(usuario.UserName);

    public static bool EsCedula(string? texto) => !string.IsNullOrEmpty(texto) && texto.All(char.IsAsciiDigit);

    public async Task<IdentityResult> ValidateAsync(UserManager<Usuario> manager, Usuario user)
    {
        var describer = manager.ErrorDescriber;
        if (EsUsuarioConductor(user))
        {
            return string.IsNullOrEmpty(user.Email)
                ? IdentityResult.Success
                : IdentityResult.Failed(new IdentityError { Code = "ConductorConCorreo", Description = "El usuario de un conductor no lleva correo." });
        }

        var correo = user.Email;
        if (string.IsNullOrWhiteSpace(correo) || !new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(correo))
        {
            return IdentityResult.Failed(describer.InvalidEmail(correo));
        }
        var otro = await manager.FindByEmailAsync(correo);
        if (otro is not null && otro.Id != user.Id)
        {
            return IdentityResult.Failed(describer.DuplicateEmail(correo));
        }
        return IdentityResult.Success;
    }
}
