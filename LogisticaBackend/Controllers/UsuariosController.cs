using LogisticaBackend.Auth;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.DTOs;
using LogisticaBackend.Middleware;
using LogisticaBackend.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using LogisticaBackend.Configuration;

namespace LogisticaBackend.Controllers;

/// <summary>Gestión de usuarios. No hay registro público: solo un Administrador crea cuentas.</summary>
[ApiController]
[Route("api/usuarios")]
[Produces("application/json")]
[Authorize(Policy = Politicas.SoloAdministrador)]
public class UsuariosController : ControllerBase
{
    private readonly UserManager<Usuario> _userManager;
    private readonly TimeProvider _reloj;
    private readonly IAuditoriaService _auditoria;
    private readonly SesionesUsuario _sesiones;
    private readonly SeguridadOptions _seguridad;
    private readonly ILogger<UsuariosController> _logger;
    private readonly LogisticaBackend.Data.AppDbContext _db;

    public UsuariosController(UserManager<Usuario> userManager, TimeProvider reloj, IAuditoriaService auditoria,
        IOptions<SeguridadOptions> seguridad, ILogger<UsuariosController> logger, LogisticaBackend.Data.AppDbContext db,
        SesionesUsuario sesiones)
    {
        _db = db;
        _sesiones = sesiones;
        _seguridad = seguridad.Value;
        _userManager = userManager;
        _reloj = reloj;
        _auditoria = auditoria;
        _logger = logger;
    }

    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<UsuarioDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Listar(CancellationToken cancellationToken)
    {
        // Los usuarios de la app de conductores no son del panel: no llevan correo y se manejan desde Conductores.
        var usuarios = await _userManager.Users.AsNoTracking()
            .Where(u => u.Email != null)
            .OrderBy(u => u.NombreCompleto)
            .ToListAsync(cancellationToken);

        var resultado = new List<UsuarioDto>(usuarios.Count);
        foreach (var u in usuarios)
        {
            resultado.Add(await ADtoAsync(u));
        }
        return Ok(resultado);
    }

    /// <summary>Crea el usuario con una contraseña temporal que se muestra una sola vez.</summary>
    [HttpPost]
    [ProducesResponseType(typeof(UsuarioCreadoDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Crear([FromBody] CrearUsuarioDto dto)
    {
        var email = dto.Email.Trim();
        var usuario = new Usuario
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            NombreCompleto = dto.NombreCompleto.Trim(),
            Activo = true,
            CreadoEn = _reloj.GetUtcNow().UtcDateTime,
        };
        usuario.IniciarPasswordTemporal(_reloj.GetUtcNow().UtcDateTime, _seguridad.VigenciaPasswordTemporal);

        var passwordTemporal = await GeneradorPassword.GenerarValidaAsync(p => CumplePoliticaAsync(usuario, p));
        // Fase 3, bloque 7: los cambios de UserManager y la auditoría, en una sola transacción.
        await using var transaccion = await _db.Database.BeginTransactionAsync();
        var creado = await _userManager.CreateAsync(usuario, passwordTemporal);
        if (!creado.Succeeded)
        {
            return ErroresIdentity(creado, nameof(CrearUsuarioDto.Email));
        }
        await _userManager.AddToRoleAsync(usuario, dto.Rol);
        _auditoria.Registrar(AccionesAuditoria.UsuarioCreado, true, IdActual(), "Usuario", usuario.Id.ToString(),
            new { rol = dto.Rol });
        await _db.SaveChangesAsync();
        await transaccion.CommitAsync();

        _logger.LogInformation("Administrador {AdminId} creó el usuario {UsuarioId} con rol {Rol}.", IdActual(), usuario.Id, dto.Rol);
        return StatusCode(StatusCodes.Status201Created, new UsuarioCreadoDto(await ADtoAsync(usuario), passwordTemporal));
    }

    /// <summary>True si la contraseña pasa todos los validadores de Identity para este usuario.</summary>
    private async Task<bool> CumplePoliticaAsync(Usuario usuario, string password)
    {
        foreach (var validador in _userManager.PasswordValidators)
        {
            if (!(await validador.ValidateAsync(_userManager, usuario, password)).Succeeded) return false;
        }
        return true;
    }

    [HttpPut("{id:guid}/rol")]
    [ProducesResponseType(typeof(UsuarioDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CambiarRol(Guid id, [FromBody] CambiarRolDto dto)
    {
        var usuario = await BuscarDelPanelAsync(id);
        if (usuario is null) return NoEncontrado();
        // Fase 3, bloque 7: los cambios de UserManager y la auditoría, en una sola transacción.
        await using var transaccion = await _db.Database.BeginTransactionAsync();

        var rolesActuales = await _userManager.GetRolesAsync(usuario);
        if (rolesActuales.Contains(Roles.Administrador) && dto.Rol != Roles.Administrador
            && await EsUltimoAdministradorActivoAsync(usuario))
        {
            return Conflicto("No se puede quitar el rol al último administrador activo.");
        }

        await _userManager.RemoveFromRolesAsync(usuario, rolesActuales);
        await _userManager.AddToRoleAsync(usuario, dto.Rol);
        await _userManager.UpdateSecurityStampAsync(usuario);
        _auditoria.Registrar(AccionesAuditoria.RolCambiado, true, IdActual(), "Usuario", usuario.Id.ToString(),
            new { rolAnterior = rolesActuales.FirstOrDefault(), rolNuevo = dto.Rol });
        await _sesiones.RevocarTodasAsync(usuario.Id);
        await _db.SaveChangesAsync();
        await transaccion.CommitAsync();
        _sesiones.OlvidarCache();

        _logger.LogInformation("Administrador {AdminId} cambió el rol del usuario {UsuarioId} a {Rol}.", IdActual(), usuario.Id, dto.Rol);
        return Ok(await ADtoAsync(usuario));
    }

    [HttpPut("{id:guid}/estado")]
    [ProducesResponseType(typeof(UsuarioDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CambiarEstado(Guid id, [FromBody] CambiarEstadoDto dto)
    {
        var usuario = await BuscarDelPanelAsync(id);
        if (usuario is null) return NoEncontrado();
        // Fase 3, bloque 7: los cambios de UserManager y la auditoría, en una sola transacción.
        await using var transaccion = await _db.Database.BeginTransactionAsync();

        if (!dto.Activo)
        {
            if (usuario.Id == IdActual())
            {
                return Conflicto("No puede desactivar su propia cuenta.");
            }
            if (await _userManager.IsInRoleAsync(usuario, Roles.Administrador) && await EsUltimoAdministradorActivoAsync(usuario))
            {
                return Conflicto("No se puede desactivar al último administrador activo.");
            }

            usuario.Activo = false;
            await _userManager.UpdateAsync(usuario);
            await _userManager.SetLockoutEndDateAsync(usuario, DateTimeOffset.MaxValue);
        }
        else
        {
            usuario.Activo = true;
            await _userManager.UpdateAsync(usuario);
            await _userManager.SetLockoutEndDateAsync(usuario, null);
            await _userManager.ResetAccessFailedCountAsync(usuario);
        }

        await _userManager.UpdateSecurityStampAsync(usuario);
        _auditoria.Registrar(dto.Activo ? AccionesAuditoria.UsuarioActivado : AccionesAuditoria.UsuarioDesactivado,
            true, IdActual(), "Usuario", usuario.Id.ToString());
        await _sesiones.RevocarTodasAsync(usuario.Id);
        await _db.SaveChangesAsync();
        await transaccion.CommitAsync();
        _sesiones.OlvidarCache();

        _logger.LogInformation("Administrador {AdminId} cambió el estado del usuario {UsuarioId}. Activo: {Activo}.", IdActual(), usuario.Id, dto.Activo);
        return Ok(await ADtoAsync(usuario));
    }

    /// <summary>
    /// Genera una contraseña temporal nueva (24 h, un solo uso) cuando la anterior venció, ya se usó
    /// o el usuario olvidó la suya. Cierra sus sesiones abiertas.
    /// </summary>
    [HttpPost("{id:guid}/password-temporal")]
    [ProducesResponseType(typeof(UsuarioCreadoDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> RegenerarPasswordTemporal(Guid id)
    {
        var usuario = await BuscarDelPanelAsync(id);
        if (usuario is null) return NoEncontrado();
        // Fase 3, bloque 7: los cambios de UserManager y la auditoría, en una sola transacción.
        await using var transaccion = await _db.Database.BeginTransactionAsync();

        var passwordTemporal = await GeneradorPassword.GenerarValidaAsync(p => CumplePoliticaAsync(usuario, p));
        var token = await _userManager.GeneratePasswordResetTokenAsync(usuario);
        var resultado = await _userManager.ResetPasswordAsync(usuario, token, passwordTemporal); // rota el stamp
        if (!resultado.Succeeded)
        {
            return ErroresIdentity(resultado, "password");
        }

        usuario.IniciarPasswordTemporal(_reloj.GetUtcNow().UtcDateTime, _seguridad.VigenciaPasswordTemporal);
        await _userManager.UpdateAsync(usuario);
        await _userManager.ResetAccessFailedCountAsync(usuario);

        _auditoria.Registrar(AccionesAuditoria.PasswordTemporalRegenerada, true, IdActual(), "Usuario", usuario.Id.ToString());
        await _sesiones.RevocarTodasAsync(usuario.Id);
        await _db.SaveChangesAsync();
        await transaccion.CommitAsync();
        _sesiones.OlvidarCache();
        _logger.LogInformation("Administrador {AdminId} generó una contraseña temporal para {UsuarioId}.", IdActual(), usuario.Id);
        return Ok(new UsuarioCreadoDto(await ADtoAsync(usuario), passwordTemporal));
    }

    /// <summary>Desactiva el 2FA del usuario y cierra sus sesiones. Deberá configurarlo de nuevo al entrar.</summary>
    [HttpPost("{id:guid}/reiniciar-2fa")]
    [ProducesResponseType(typeof(UsuarioDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Reiniciar2fa(Guid id)
    {
        var usuario = await BuscarDelPanelAsync(id);
        if (usuario is null) return NoEncontrado();
        // Fase 3, bloque 7: los cambios de UserManager y la auditoría, en una sola transacción.
        await using var transaccion = await _db.Database.BeginTransactionAsync();

        await _userManager.SetTwoFactorEnabledAsync(usuario, false);
        await _userManager.ResetAuthenticatorKeyAsync(usuario);
        await _userManager.GenerateNewTwoFactorRecoveryCodesAsync(usuario, 0); // invalida los códigos anteriores
        await _userManager.UpdateSecurityStampAsync(usuario);
        _auditoria.Registrar(AccionesAuditoria.DosFactoresReiniciado, true, IdActual(), "Usuario", usuario.Id.ToString());
        await _sesiones.RevocarTodasAsync(usuario.Id);
        await _db.SaveChangesAsync();
        await transaccion.CommitAsync();
        _sesiones.OlvidarCache();

        _logger.LogInformation("Administrador {AdminId} reinició el 2FA del usuario {UsuarioId}.", IdActual(), usuario.Id);
        return Ok(await ADtoAsync(usuario));
    }

    /// <summary>Sesiones abiertas del usuario, la de uso más reciente primero.</summary>
    [HttpGet("{id:guid}/sesiones")]
    [ProducesResponseType(typeof(IReadOnlyList<SesionUsuarioDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Sesiones(Guid id, CancellationToken cancellationToken)
    {
        if (await BuscarDelPanelAsync(id) is null) return NoEncontrado();
        var actual = ConfiguracionIdentidad.LeerSesion(User)?.Id;
        var sesiones = await _sesiones.ActivasAsync(id, cancellationToken);
        return Ok(sesiones.Select(s => new SesionUsuarioDto(s.Id, s.CreadaEn, s.UltimoUsoEn, s.Ip, s.Agente, s.Id == actual)).ToList());
    }

    /// <summary>Cierra una sesión del usuario. Deja de servir en la siguiente petición.</summary>
    [HttpPost("{id:guid}/sesiones/{sesionId:guid}/cerrar")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> CerrarSesion(Guid id, Guid sesionId)
    {
        await using var transaccion = await _db.Database.BeginTransactionAsync();
        if (!await _sesiones.RevocarAsync(sesionId, id))
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: "No encontrado", detail: "La sesión no existe o ya estaba cerrada.");
        }
        _auditoria.Registrar(AccionesAuditoria.SesionesCerradas, true, IdActual(), "Usuario", id.ToString(), new { cerradas = 1 });
        await _db.SaveChangesAsync();
        await transaccion.CommitAsync();
        _sesiones.OlvidarCache();
        return NoContent();
    }

    /// <summary>Cierra todas las sesiones del usuario. Si es el propio administrador, conserva la actual.</summary>
    [HttpPost("{id:guid}/sesiones/cerrar")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> CerrarSesiones(Guid id)
    {
        if (await BuscarDelPanelAsync(id) is null) return NoEncontrado();
        await using var transaccion = await _db.Database.BeginTransactionAsync();
        var cerradas = await _sesiones.RevocarTodasAsync(id, salvo: ConfiguracionIdentidad.LeerSesion(User)?.Id);
        _auditoria.Registrar(AccionesAuditoria.SesionesCerradas, true, IdActual(), "Usuario", id.ToString(), new { cerradas });
        await _db.SaveChangesAsync();
        await transaccion.CommitAsync();
        _sesiones.OlvidarCache();
        return NoContent();
    }

    // ---------------------------------------------------------------- auxiliares

    private async Task<bool> EsUltimoAdministradorActivoAsync(Usuario usuario)
    {
        var admins = await _userManager.GetUsersInRoleAsync(Roles.Administrador);
        return !admins.Any(a => a.Id != usuario.Id && a.Activo);
    }

    private async Task<UsuarioDto> ADtoAsync(Usuario u)
    {
        var rol = (await _userManager.GetRolesAsync(u)).FirstOrDefault();
        var ahora = _reloj.GetUtcNow();
        var bloqueado = u.LockoutEnd.HasValue && u.LockoutEnd.Value > ahora;
        var temporalInutilizable = u.DebeCambiarPassword && !u.PasswordTemporalVigente(ahora.UtcDateTime);
        return new UsuarioDto(u.Id, u.Email!, u.NombreCompleto, rol, u.Activo, u.TwoFactorEnabled,
            u.DebeCambiarPassword, bloqueado, u.CreadoEn, u.UltimoAcceso,
            u.PendienteActivacion, u.PasswordTemporalExpiraEn, temporalInutilizable, u.Foto);
    }

    private Guid? IdActual() => Guid.TryParse(_userManager.GetUserId(User), out var id) ? id : null;

    private ObjectResult NoEncontrado() =>
        Problem(statusCode: StatusCodes.Status404NotFound, title: "No encontrado", detail: "El usuario no existe.");

    private ObjectResult Conflicto(string detalle) =>
        Problem(statusCode: StatusCodes.Status409Conflict, title: "Operación no permitida", detail: detalle);

    private ObjectResult ErroresIdentity(IdentityResult resultado, string campo) =>
        Problemas.Validacion(HttpContext, new Dictionary<string, string[]>
        {
            [campo] = resultado.Errors.Select(e => e.Description).ToArray()
        });

    /// <summary>Un usuario del panel. El de un conductor (cédula, sin correo) no se toca desde aquí: 404.</summary>
    private async Task<Usuario?> BuscarDelPanelAsync(Guid id) =>
        await _userManager.FindByIdAsync(id.ToString()) is { } u && !UsuarioCorreoValidator.EsUsuarioConductor(u) ? u : null;
}
