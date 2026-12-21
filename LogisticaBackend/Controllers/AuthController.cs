using System.Security.Claims;
using System.Text;
using LogisticaBackend.Auth;
using LogisticaBackend.Configuration;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.DTOs;
using LogisticaBackend.Middleware;
using LogisticaBackend.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace LogisticaBackend.Controllers;

[ApiController]
[Route("api/auth")]
[Produces("application/json")]
public class AuthController : ControllerBase
{
    public const string MensajeLoginFallido = "Usuario o contraseña incorrectos.";
    public const string MensajeCodigoFallido = "El código no es válido o la verificación expiró. Inicie sesión de nuevo.";
    private const int CantidadCodigosRecuperacion = 10;

    private readonly UserManager<Usuario> _userManager;
    private readonly SignInManager<Usuario> _signInManager;
    private readonly SeguridadOptions _seguridad;
    private readonly TimeProvider _reloj;
    private readonly LimitadorLoginPorUsuario _limitador;
    private readonly IAuditoriaService _auditoria;
    private readonly SesionesUsuario _sesiones;
    private readonly ILogger<AuthController> _logger;

    public AuthController(
        UserManager<Usuario> userManager,
        SignInManager<Usuario> signInManager,
        IOptions<SeguridadOptions> seguridad,
        TimeProvider reloj,
        LimitadorLoginPorUsuario limitador,
        IAuditoriaService auditoria,
        SesionesUsuario sesiones,
        ILogger<AuthController> logger)
    {
        _userManager = userManager;
        _signInManager = signInManager;
        _seguridad = seguridad.Value;
        _reloj = reloj;
        _limitador = limitador;
        _auditoria = auditoria;
        _sesiones = sesiones;
        _logger = logger;
    }

    /// <summary>
    /// Entrega la cookie XSRF-TOKEN (legible por JavaScript). El frontend la llama al cargar;
    /// las respuestas de login, 2FA y logout la renuevan solas porque el token va ligado al usuario.
    /// </summary>
    [HttpGet("antiforgery")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public IActionResult Antiforgery()
    {
        // Las cookies antiforgery son Secure: por http la API lanzaba una excepción (500). Detrás de Caddy
        // siempre llega como https (X-Forwarded-Proto); un acceso directo al puerto recibe un 400 claro (H45).
        if (!Request.IsHttps)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Conexión no segura",
                detail: "El token de seguridad solo se entrega por HTTPS.");
        }
        ConfiguracionAntiforgery.EmitirTokens(HttpContext);
        return NoContent();
    }

    /// <summary>Primer paso: correo y contraseña. Respuesta idéntica si el usuario no existe, está bloqueado o inactivo.</summary>
    [HttpPost("login")]
    [EnableRateLimiting(LimitesPeticiones.PoliticaLogin)]
    [AllowAnonymous]
    [ProducesResponseType(typeof(LoginRespuestaDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Login([FromBody] LoginDto dto)
    {
        if (_limitador.Intentar("correo:" + dto.Email) is { } espera)
        {
            return LimiteExcedido(espera);
        }

        var usuario = await _userManager.FindByEmailAsync(dto.Email.Trim());
        // Un conductor no tiene correo, pero si alguna vez lo tuviera, igual no entra al panel: su login es el de la app.
        if (usuario is not null && (UsuarioCorreoValidator.EsUsuarioConductor(usuario) || await _userManager.IsInRoleAsync(usuario, Roles.Conductor)))
        {
            usuario = null;
        }
        if (usuario is null)
        {
            HashFicticio.Verificar(_userManager.PasswordHasher, dto.Password);
            _logger.LogInformation("Login fallido: usuario inexistente.");
            // No se guarda el correo intentado: puede ser una contraseña escrita en el campo equivocado.
            await _auditoria.RegistrarAparteAsync(AccionesAuditoria.LoginFallido, false, detalle: new { motivo = "usuario_inexistente" });
            return LoginFallido();
        }

        var ahora = _reloj.GetUtcNow().UtcDateTime;
        if (usuario.DebeCambiarPassword && !usuario.PasswordTemporalVigente(ahora))
        {
            // Contraseña temporal vencida (24 h) o ya usada: mismo mensaje genérico. El administrador
            // ve el estado y debe generar una nueva.
            HashFicticio.Verificar(_userManager.PasswordHasher, dto.Password);
            var motivoTemporal = usuario.PasswordTemporalUsadaEn is not null ? "password_temporal_usada" : "password_temporal_vencida";
            await _auditoria.RegistrarAparteAsync(AccionesAuditoria.LoginFallido, false, usuario.Id, "Usuario", usuario.Id.ToString(),
                new { motivo = motivoTemporal });
            return LoginFallido();
        }

        var bloqueadoAntes = await _userManager.IsLockedOutAsync(usuario);
        var resultado = await _signInManager.PasswordSignInAsync(usuario, dto.Password, isPersistent: false, lockoutOnFailure: true);

        if ((resultado.Succeeded || resultado.RequiresTwoFactor) && usuario.DebeCambiarPassword)
        {
            // Primer uso de la contraseña temporal: queda consumida.
            usuario.PasswordTemporalUsadaEn = ahora;
            await _userManager.UpdateAsync(usuario);
        }

        if (resultado.RequiresTwoFactor)
        {
            await _auditoria.RegistrarAparteAsync(AccionesAuditoria.LoginExitoso, true, usuario.Id, "Usuario", usuario.Id.ToString(),
                new { paso = "password", requiere2fa = true });
            return Ok(new LoginRespuestaDto(Requiere2fa: true, _seguridad.DiasRecordarEquipo));
        }

        if (resultado.Succeeded)
        {
            // Con 2FA activo solo se llega aquí desde un equipo recordado: la sesión es completa.
            // Sin 2FA, la sesión queda limitada a configurarlo.
            var equipoRecordado = usuario.TwoFactorEnabled;
            await RegistrarAccesoAsync(usuario);
            await RenovarTokenCsrfAsync(usuario);
            await _auditoria.RegistrarAparteAsync(AccionesAuditoria.LoginExitoso, true, usuario.Id, "Usuario", usuario.Id.ToString(),
                new { paso = "password", requiere2fa = false, sesionLimitada = !equipoRecordado });
            if (equipoRecordado)
            {
                _logger.LogInformation("Usuario {UsuarioId} entró sin código: equipo recordado.", usuario.Id);
                await _auditoria.RegistrarAparteAsync(AccionesAuditoria.SegundoFactorOmitido, true, usuario.Id, "Usuario", usuario.Id.ToString(),
                    new { motivo = "equipo_recordado" });
            }
            return Ok(new LoginRespuestaDto(Requiere2fa: false, _seguridad.DiasRecordarEquipo));
        }

        if (resultado.IsLockedOut || resultado.IsNotAllowed)
        {
            // Identity no verifica la contraseña en estos casos; se iguala el tiempo de respuesta.
            HashFicticio.Verificar(_userManager.PasswordHasher, dto.Password);
        }
        _logger.LogInformation("Login fallido para el usuario {UsuarioId}. Bloqueado: {Bloqueado}. Inactivo: {Inactivo}.",
            usuario.Id, resultado.IsLockedOut, resultado.IsNotAllowed);
        var motivo = resultado.IsNotAllowed ? "inactivo" : resultado.IsLockedOut ? "bloqueado" : "credenciales";
        await _auditoria.RegistrarAparteAsync(AccionesAuditoria.LoginFallido, false, usuario.Id, "Usuario", usuario.Id.ToString(), new { motivo });
        await AuditarBloqueoSiOcurrioAsync(usuario, bloqueadoAntes, "password");
        return LoginFallido();
    }

    /// <summary>Segundo paso con el código de la app autenticadora. Opcionalmente recuerda este navegador.</summary>
    [HttpPost("login-2fa")]
    [EnableRateLimiting(LimitesPeticiones.PoliticaLogin)]
    [AllowAnonymous]
    [ProducesResponseType(typeof(UsuarioActualDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Login2fa([FromBody] Login2faDto dto)
    {
        var usuario = await _signInManager.GetTwoFactorAuthenticationUserAsync();
        if (usuario is null)
        {
            return CodigoFallido();
        }
        if (_limitador.Intentar("usuario:" + usuario.Id) is { } espera)
        {
            return LimiteExcedido(espera);
        }

        var bloqueadoAntes = await _userManager.IsLockedOutAsync(usuario);
        var codigo = NormalizarCodigoTotp(dto.Codigo);
        var resultado = await _signInManager.TwoFactorAuthenticatorSignInAsync(codigo, isPersistent: false, rememberClient: dto.RecordarEquipo);
        return await ResultadoSegundoFactorAsync(usuario, resultado, "totp", bloqueadoAntes, dto.RecordarEquipo);
    }

    /// <summary>Segundo paso con un código de recuperación (cada código sirve una sola vez).</summary>
    [HttpPost("login-recuperacion")]
    [EnableRateLimiting(LimitesPeticiones.PoliticaLogin)]
    [AllowAnonymous]
    [ProducesResponseType(typeof(UsuarioActualDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> LoginRecuperacion([FromBody] CodigoDto dto)
    {
        var usuario = await _signInManager.GetTwoFactorAuthenticationUserAsync();
        if (usuario is null)
        {
            return CodigoFallido();
        }
        if (_limitador.Intentar("usuario:" + usuario.Id) is { } espera)
        {
            return LimiteExcedido(espera);
        }

        var bloqueadoAntes = await _userManager.IsLockedOutAsync(usuario);
        var resultado = await _signInManager.TwoFactorRecoveryCodeSignInAsync(UsuarioStore.NormalizarCodigo(dto.Codigo));
        return await ResultadoSegundoFactorAsync(usuario, resultado, "recuperacion", bloqueadoAntes);
    }

    [HttpPost("logout")]
    [Authorize(Policy = Politicas.SesionIniciada)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout()
    {
        var id = IdActual();
        // Primero en el servidor: una copia de la cookie deja de servir ya (H08).
        if (ConfiguracionIdentidad.LeerSesion(User) is { } sesion) await _sesiones.RevocarAsync(sesion.Id, sesion.UsuarioId);
        await _signInManager.SignOutAsync();
        await RenovarTokenCsrfAsync(null);
        await _auditoria.RegistrarAparteAsync(AccionesAuditoria.Logout, true, id, "Usuario", id?.ToString());
        return NoContent();
    }

    /// <summary>
    /// Este navegador vuelve a pedir el código en el próximo inicio de sesión. La sesión actual sigue abierta.
    /// Cerrar sesión no lo hace a propósito: el recuerdo es del equipo, no de la sesión.
    /// </summary>
    [HttpPost("olvidar-equipo")]
    [Authorize(Policy = Politicas.SesionIniciada)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> OlvidarEquipo()
    {
        var id = IdActual();
        await _signInManager.ForgetTwoFactorClientAsync();
        await _auditoria.RegistrarAparteAsync(AccionesAuditoria.EquipoOlvidado, true, id, "Usuario", id?.ToString());
        return NoContent();
    }

    [HttpGet("me")]
    [Authorize(Policy = Politicas.SesionIniciada)]
    [ProducesResponseType(typeof(UsuarioActualDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Me()
    {
        var usuario = await _userManager.GetUserAsync(User);
        if (usuario is null)
        {
            await _signInManager.SignOutAsync();
            return Unauthorized();
        }
        return Ok(await CrearUsuarioActualAsync(usuario, User.HasClaim(ClaimsSeguridad.Amr, ClaimsSeguridad.AmrMfa),
            await _signInManager.IsTwoFactorClientRememberedAsync(usuario)));
    }

    [HttpPost("cambiar-password")]
    [Authorize(Policy = Politicas.SesionIniciada)]
    [EnableRateLimiting(LimitesPeticiones.PoliticaCuenta)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> CambiarPassword([FromBody] CambiarPasswordDto dto)
    {
        var usuario = await _userManager.GetUserAsync(User);
        if (usuario is null) return Unauthorized();

        var resultado = await _userManager.ChangePasswordAsync(usuario, dto.PasswordActual, dto.PasswordNueva);
        if (!resultado.Succeeded)
        {
            if (resultado.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.PasswordMismatch)))
            {
                await _userManager.AccessFailedAsync(usuario); // evita adivinar la contraseña actual sin límite
            }
            await _auditoria.RegistrarAparteAsync(AccionesAuditoria.CambioPassword, false, usuario.Id, "Usuario", usuario.Id.ToString(),
                new { errores = resultado.Errors.Select(e => e.Code).ToArray() });
            return ErroresIdentity(resultado, nameof(CambiarPasswordDto.PasswordNueva));
        }

        // ChangePasswordAsync ya rotó el security stamp. Se cierran las demás sesiones; la actual sigue.
        await _sesiones.RevocarTodasAsync(usuario.Id, salvo: ConfiguracionIdentidad.LeerSesion(User)?.Id);
        usuario.FinalizarPasswordTemporal();
        await _userManager.UpdateAsync(usuario);
        await _signInManager.RefreshSignInAsync(usuario); // conserva amr=mfa y el inicio de la sesión
        _logger.LogInformation("Usuario {UsuarioId} cambió su contraseña.", usuario.Id);
        await _auditoria.RegistrarAparteAsync(AccionesAuditoria.CambioPassword, true, usuario.Id, "Usuario", usuario.Id.ToString());
        return NoContent();
    }

    /// <summary>Genera una clave TOTP nueva. Solo si el usuario aún no tiene 2FA activo.</summary>
    [HttpPost("2fa/configurar")]
    [Authorize(Policy = Politicas.SesionIniciada)]
    [EnableRateLimiting(LimitesPeticiones.PoliticaCuenta)]
    [ProducesResponseType(typeof(Configurar2faRespuestaDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Configurar2fa()
    {
        var usuario = await _userManager.GetUserAsync(User);
        if (usuario is null) return Unauthorized();
        if (usuario.TwoFactorEnabled) return Ya2faConfigurado();

        await _userManager.ResetAuthenticatorKeyAsync(usuario); // rota el security stamp
        await _signInManager.RefreshSignInAsync(usuario);
        var clave = await _userManager.GetAuthenticatorKeyAsync(usuario) ?? throw new InvalidOperationException("No se generó la clave TOTP.");

        return Ok(new Configurar2faRespuestaDto(FormatearClave(clave), CrearUriOtpauth(usuario.Email!, clave)));
    }

    /// <summary>Confirma el primer código TOTP, activa el 2FA y entrega los códigos de recuperación una sola vez.</summary>
    [HttpPost("2fa/verificar")]
    [Authorize(Policy = Politicas.SesionIniciada)]
    [EnableRateLimiting(LimitesPeticiones.PoliticaCuenta)]
    [ProducesResponseType(typeof(CodigosRecuperacionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Verificar2fa([FromBody] CodigoDto dto)
    {
        var usuario = await _userManager.GetUserAsync(User);
        if (usuario is null) return Unauthorized();
        if (usuario.TwoFactorEnabled) return Ya2faConfigurado();

        if (await _userManager.IsLockedOutAsync(usuario))
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Código incorrecto",
                detail: "Demasiados intentos fallidos. Espere unos minutos e intente de nuevo.");
        }

        var valido = await _userManager.VerifyTwoFactorTokenAsync(
            usuario, _userManager.Options.Tokens.AuthenticatorTokenProvider, NormalizarCodigoTotp(dto.Codigo));
        if (!valido)
        {
            await _userManager.AccessFailedAsync(usuario);
            await _auditoria.RegistrarAparteAsync(AccionesAuditoria.DosFactoresConfigurado, false, usuario.Id, "Usuario", usuario.Id.ToString(),
                new { motivo = "codigo_incorrecto" });
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Código incorrecto",
                detail: "El código no coincide. Revise la hora de su teléfono e intente de nuevo.");
        }

        await _userManager.SetTwoFactorEnabledAsync(usuario, true);
        await _userManager.ResetAccessFailedCountAsync(usuario);
        var codigos = (await _userManager.GenerateNewTwoFactorRecoveryCodesAsync(usuario, CantidadCodigosRecuperacion))?.ToList() ?? new();

        // Nueva sesión, ya con segundo factor.
        await _signInManager.SignInWithClaimsAsync(usuario, isPersistent: false,
            new[] { new Claim(ClaimsSeguridad.Amr, ClaimsSeguridad.AmrMfa) });
        await RenovarTokenCsrfAsync(usuario);
        _logger.LogInformation("Usuario {UsuarioId} activó 2FA.", usuario.Id);
        await _auditoria.RegistrarAparteAsync(AccionesAuditoria.DosFactoresConfigurado, true, usuario.Id, "Usuario", usuario.Id.ToString());

        return Ok(new CodigosRecuperacionDto(codigos));
    }

    /// <summary>
    /// Invalida los códigos de recuperación anteriores y entrega 10 nuevos. Pide de nuevo la contraseña o un
    /// código TOTP: con una sesión abierta y ajena no basta. Los fallos cuentan para el bloqueo de la cuenta.
    /// </summary>
    [HttpPost("2fa/regenerar-codigos")]
    [Authorize(Policy = Politicas.SesionCompletaCualquierRol)]
    [EnableRateLimiting(LimitesPeticiones.PoliticaCuenta)]
    [ProducesResponseType(typeof(CodigosRecuperacionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> RegenerarCodigos([FromBody] RegenerarCodigosDto dto)
    {
        var usuario = await _userManager.GetUserAsync(User);
        if (usuario is null) return Unauthorized();

        var metodo = string.IsNullOrWhiteSpace(dto.Password) ? "totp" : "password";
        var bloqueadoAntes = await _userManager.IsLockedOutAsync(usuario);
        var confirmado = !bloqueadoAntes && (metodo == "password"
            ? await _userManager.CheckPasswordAsync(usuario, dto.Password!)
            : await _userManager.VerifyTwoFactorTokenAsync(usuario, _userManager.Options.Tokens.AuthenticatorTokenProvider, NormalizarCodigoTotp(dto.Codigo!)));
        if (!confirmado)
        {
            if (!bloqueadoAntes) await _userManager.AccessFailedAsync(usuario);
            await _auditoria.RegistrarAparteAsync(AccionesAuditoria.CodigosRecuperacionRegenerados, false, usuario.Id, "Usuario", usuario.Id.ToString(),
                new { metodo, motivo = bloqueadoAntes ? "bloqueado" : "credenciales" });
            await AuditarBloqueoSiOcurrioAsync(usuario, bloqueadoAntes, "regenerar_codigos");
            // 400 y no 401: la sesión sigue siendo válida.
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "No se pudo confirmar su identidad",
                detail: "La contraseña o el código no es correcto, o hubo demasiados intentos. Un código de la app sirve una sola vez: espere al siguiente.");
        }
        await _userManager.ResetAccessFailedCountAsync(usuario);

        var codigos = (await _userManager.GenerateNewTwoFactorRecoveryCodesAsync(usuario, CantidadCodigosRecuperacion))?.ToList() ?? new();
        await _signInManager.RefreshSignInAsync(usuario);
        _logger.LogInformation("Usuario {UsuarioId} regeneró sus códigos de recuperación.", usuario.Id);
        await _auditoria.RegistrarAparteAsync(AccionesAuditoria.CodigosRecuperacionRegenerados, true, usuario.Id, "Usuario", usuario.Id.ToString(), new { metodo });
        return Ok(new CodigosRecuperacionDto(codigos));
    }

    // ---------------------------------------------------------------- auxiliares

    private async Task<IActionResult> ResultadoSegundoFactorAsync(
        Usuario usuario, Microsoft.AspNetCore.Identity.SignInResult resultado, string metodo, bool bloqueadoAntes,
        bool recordarEquipo = false)
    {
        if (resultado.Succeeded)
        {
            await RegistrarAccesoAsync(usuario);
            await RenovarTokenCsrfAsync(usuario);
            int? restantes = metodo == "recuperacion" ? await _userManager.CountRecoveryCodesAsync(usuario) : null;
            await _auditoria.RegistrarAparteAsync(AccionesAuditoria.SegundoFactorExitoso, true, usuario.Id, "Usuario", usuario.Id.ToString(),
                new { metodo, codigosRecuperacionRestantes = restantes, equipoRecordadoDias = recordarEquipo ? _seguridad.DiasRecordarEquipo : (int?)null });
            return Ok(await CrearUsuarioActualAsync(usuario, sesionConMfa: true,
                recordarEquipo || await _signInManager.IsTwoFactorClientRememberedAsync(usuario)));
        }

        _logger.LogInformation("Segundo factor ({Metodo}) fallido para el usuario {UsuarioId}. Bloqueado: {Bloqueado}.",
            metodo, usuario.Id, resultado.IsLockedOut);
        await _auditoria.RegistrarAparteAsync(AccionesAuditoria.SegundoFactorFallido, false, usuario.Id, "Usuario", usuario.Id.ToString(),
            new { metodo, bloqueado = resultado.IsLockedOut, inactivo = resultado.IsNotAllowed });
        await AuditarBloqueoSiOcurrioAsync(usuario, bloqueadoAntes, metodo);
        if (resultado.IsLockedOut || resultado.IsNotAllowed)
        {
            await HttpContext.SignOutAsync(IdentityConstants.TwoFactorUserIdScheme);
        }
        return CodigoFallido();
    }

    /// <summary>
    /// SignInAsync no cambia HttpContext.User en la petición en curso; se reemplaza para que el
    /// token antiforgery nuevo quede ligado al usuario que acaba de entrar (o a nadie tras el logout).
    /// </summary>
    private async Task RenovarTokenCsrfAsync(Usuario? usuario)
    {
        HttpContext.User = usuario is null
            ? new ClaimsPrincipal(new ClaimsIdentity())
            : await _signInManager.CreateUserPrincipalAsync(usuario);
        ConfiguracionAntiforgery.EmitirTokens(HttpContext);
    }

    /// <summary>Registra el momento exacto en que la cuenta pasó a bloqueada.</summary>
    private async Task AuditarBloqueoSiOcurrioAsync(Usuario usuario, bool bloqueadoAntes, string paso)
    {
        if (!bloqueadoAntes && await _userManager.IsLockedOutAsync(usuario))
        {
            var hasta = await _userManager.GetLockoutEndDateAsync(usuario);
            await _auditoria.RegistrarAparteAsync(AccionesAuditoria.CuentaBloqueada, true, usuario.Id, "Usuario", usuario.Id.ToString(),
                new { paso, bloqueadoHastaUtc = hasta?.UtcDateTime });
        }
    }

    private Guid? IdActual() => Guid.TryParse(_userManager.GetUserId(User), out var id) ? id : null;

    private async Task RegistrarAccesoAsync(Usuario usuario)
    {
        usuario.UltimoAcceso = _reloj.GetUtcNow().UtcDateTime;
        await _userManager.UpdateAsync(usuario);
    }

    private async Task<UsuarioActualDto> CrearUsuarioActualAsync(Usuario usuario, bool sesionConMfa, bool equipoRecordado)
    {
        var roles = (await _userManager.GetRolesAsync(usuario)).ToList();
        return new UsuarioActualDto(usuario.Id, usuario.Email!, usuario.NombreCompleto, roles,
            usuario.TwoFactorEnabled, sesionConMfa, usuario.DebeCambiarPassword, equipoRecordado, usuario.Foto);
    }

    private ObjectResult LimiteExcedido(int segundos)
    {
        Response.Headers.RetryAfter = segundos.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Problemas.Crear(HttpContext, StatusCodes.Status429TooManyRequests, "Demasiadas solicitudes",
            $"Demasiados intentos. Intente de nuevo en {segundos} segundos.");
    }

    private ObjectResult LoginFallido() =>
        Problem(statusCode: StatusCodes.Status401Unauthorized, title: "No autenticado", detail: MensajeLoginFallido);

    private ObjectResult CodigoFallido() =>
        Problem(statusCode: StatusCodes.Status401Unauthorized, title: "No autenticado", detail: MensajeCodigoFallido);

    private ObjectResult Ya2faConfigurado() =>
        Problem(statusCode: StatusCodes.Status409Conflict, title: "2FA ya configurado",
            detail: "La verificación en dos pasos ya está activa. Si perdió el acceso, pida a un administrador que la reinicie.");

    private ObjectResult ErroresIdentity(IdentityResult resultado, string campo) =>
        Problemas.Validacion(HttpContext, new Dictionary<string, string[]>
        {
            [campo] = resultado.Errors.Select(e => e.Description).ToArray()
        });

    private static string NormalizarCodigoTotp(string codigo) =>
        new string(codigo.Where(char.IsDigit).ToArray());

    private static string FormatearClave(string clave)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < clave.Length; i += 4)
        {
            if (i > 0) sb.Append(' ');
            sb.Append(clave.AsSpan(i, Math.Min(4, clave.Length - i)));
        }
        return sb.ToString().ToLowerInvariant();
    }

    private string CrearUriOtpauth(string email, string clave)
    {
        var emisor = Uri.EscapeDataString(_seguridad.Emisor2fa);
        return $"otpauth://totp/{emisor}:{Uri.EscapeDataString(email)}?secret={clave}&issuer={emisor}&digits=6&period=30";
    }
}
