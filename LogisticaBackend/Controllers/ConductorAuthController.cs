using System.Globalization;
using System.Security.Claims;
using LogisticaBackend.Auth;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.DTOs;
using LogisticaBackend.Middleware;
using LogisticaBackend.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace LogisticaBackend.Controllers;

/// <summary>
/// Ingreso del conductor a la app web: cédula y clave (o el código temporal que le dio la oficina). Sin 2FA, porque
/// los conductores no tienen cómo recibirlo; lo compensan el bloqueo tras 5 intentos durante 15 minutos (el de
/// Identity), el límite por IP y por cédula, la respuesta idéntica ante cualquier fallo (con el mismo tiempo) y la
/// auditoría. No hay "olvidé mi clave": el conductor llama a la oficina y un Administrador restablece el acceso.
/// </summary>
[ApiController]
[Route("api/conductor/auth")]
[Produces("application/json")]
public class ConductorAuthController : ControllerBase
{
    public const string MensajeIngresoFallido = "Cédula o clave incorrecta.";

    private readonly AppDbContext _db;
    private readonly UserManager<Usuario> _userManager;
    private readonly SignInManager<Usuario> _signInManager;
    private readonly SesionesUsuario _sesiones;
    private readonly LimitadorLoginPorUsuario _limitador;
    private readonly PoliticaClaveConductor _politica;
    private readonly IAuditoriaService _auditoria;
    private readonly TimeProvider _reloj;
    private readonly ILogger<ConductorAuthController> _log;

    public ConductorAuthController(AppDbContext db, UserManager<Usuario> userManager, SignInManager<Usuario> signInManager,
        SesionesUsuario sesiones, LimitadorLoginPorUsuario limitador, PoliticaClaveConductor politica, IAuditoriaService auditoria,
        TimeProvider reloj, ILogger<ConductorAuthController> log)
    {
        _db = db;
        _userManager = userManager;
        _signInManager = signInManager;
        _sesiones = sesiones;
        _limitador = limitador;
        _politica = politica;
        _auditoria = auditoria;
        _reloj = reloj;
        _log = log;
    }

    /// <summary>Token antiforgery ligado a la sesión del conductor (o a ninguna, antes de entrar).</summary>
    [HttpGet("antiforgery")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public IActionResult Antiforgery()
    {
        if (!Request.IsHttps)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Conexión no segura",
                detail: "El token de seguridad solo se entrega por HTTPS.");
        }
        ConfiguracionAntiforgery.EmitirTokens(HttpContext, ConfiguracionAntiforgery.NombreCookieJsConductor);
        return NoContent();
    }

    [HttpPost("ingresar")]
    [AllowAnonymous]
    [EnableRateLimiting(LimitesPeticiones.PoliticaLoginConductor)]
    [ProducesResponseType(typeof(SesionConductorDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Ingresar([FromBody] IngresarConductorDto dto, CancellationToken cancellationToken)
    {
        var cedula = new string((dto.Cedula ?? "").Where(char.IsAsciiDigit).ToArray());
        var clave = dto.Clave ?? "";
        if (_limitador.Intentar("cedula:" + cedula) is { } espera)
        {
            Response.Headers.RetryAfter = espera.ToString(CultureInfo.InvariantCulture);
            return Problemas.Crear(HttpContext, StatusCodes.Status429TooManyRequests, "Demasiados intentos",
                $"Hiciste muchos intentos. Espera {espera} segundos y vuelve a probar.");
        }

        var (usuario, conductor) = await BuscarAsync(cedula, cancellationToken);
        if (usuario is null || conductor is null)
        {
            HashFicticio.Verificar(_userManager.PasswordHasher, clave);
            // Ni la cédula ni la clave quedan en la auditoría: la cédula intentada puede ser de otra persona.
            await _auditoria.RegistrarAparteAsync(AccionesAuditoria.ConductorIngresoFallido, false, detalle: new { motivo = "sin_acceso" }, cancellationToken: cancellationToken);
            return Fallido();
        }

        var ahora = _reloj.GetUtcNow().UtcDateTime;
        var conCodigo = usuario.DebeCambiarPassword;
        if (conCodigo && !usuario.PasswordTemporalVigente(ahora))
        {
            HashFicticio.Verificar(_userManager.PasswordHasher, clave);
            await AuditarFalloAsync(usuario, conductor, usuario.PasswordTemporalUsadaEn is not null ? "codigo_usado" : "codigo_vencido", cancellationToken);
            return Fallido();
        }

        var bloqueadoAntes = await _userManager.IsLockedOutAsync(usuario);
        // El código se guarda normalizado: el conductor puede escribirlo con minúsculas, espacios o guiones.
        var resultado = await _signInManager.CheckPasswordSignInAsync(usuario, conCodigo ? CodigoTemporalConductor.Normalizar(clave) : clave,
            lockoutOnFailure: true);
        if (!resultado.Succeeded)
        {
            if (resultado.IsLockedOut || resultado.IsNotAllowed) HashFicticio.Verificar(_userManager.PasswordHasher, clave);
            await AuditarFalloAsync(usuario, conductor, resultado.IsNotAllowed ? "inactivo" : resultado.IsLockedOut ? "bloqueado" : "credenciales", cancellationToken);
            if (!bloqueadoAntes && await _userManager.IsLockedOutAsync(usuario))
            {
                await _auditoria.RegistrarAparteAsync(AccionesAuditoria.ConductorBloqueado, false, usuario.Id, "Conductor",
                    conductor.Id.ToString(CultureInfo.InvariantCulture), new { minutos = 15 }, cancellationToken);
            }
            return Fallido();
        }

        if (conCodigo) usuario.PasswordTemporalUsadaEn = ahora; // el código sirve una sola vez
        usuario.UltimoAcceso = ahora;
        await _userManager.UpdateAsync(usuario);

        var idSesion = await _sesiones.CrearAsync(usuario.Id, HttpContext);
        await SesionConductor.IniciarAsync(HttpContext, SesionConductor.Principal(usuario, conductor, idSesion, debeCambiarClave: conCodigo));
        ConfiguracionAntiforgery.EmitirTokens(HttpContext, ConfiguracionAntiforgery.NombreCookieJsConductor);
        await _auditoria.RegistrarAparteAsync(AccionesAuditoria.ConductorIngresoExitoso, true, usuario.Id, "Conductor",
            conductor.Id.ToString(CultureInfo.InvariantCulture), new { conCodigoTemporal = conCodigo }, cancellationToken);
        return Ok(ADto(conductor, conCodigo));
    }

    /// <summary>Estado de la sesión: la app lo usa al abrir para saber qué pantalla mostrar.</summary>
    [HttpGet("sesion")]
    [Authorize(Policy = Politicas.SesionConductor)]
    [ProducesResponseType(typeof(SesionConductorDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Sesion(CancellationToken cancellationToken)
    {
        var conductor = await _db.Conductores.AsNoTracking().FirstAsync(c => c.Id == ConductorId(), cancellationToken);
        return Ok(ADto(conductor, User.HasClaim(ClaimsSeguridad.DebeCambiarPassword, "true")));
    }

    /// <summary>
    /// Clave propia. Con la sesión del código temporal no pide la actual (el código ya se usó); con la sesión
    /// completa, sí. Cierra las demás sesiones del conductor y deja esta completa.
    /// </summary>
    [HttpPost("cambiar-clave")]
    [Authorize(Policy = Politicas.SesionConductor)]
    [EnableRateLimiting(LimitesPeticiones.PoliticaCuenta)]
    [ProducesResponseType(typeof(SesionConductorDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> CambiarClave([FromBody] CambiarClaveConductorDto dto, CancellationToken cancellationToken)
    {
        var usuario = await _userManager.FindByIdAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var conductor = await _db.Conductores.FirstOrDefaultAsync(c => c.Id == ConductorId() && c.UsuarioId == usuario!.Id, cancellationToken);
        if (usuario is null || conductor is null) return Fallido();

        var conCodigo = User.HasClaim(ClaimsSeguridad.DebeCambiarPassword, "true");
        if (!conCodigo && !await _userManager.CheckPasswordAsync(usuario, dto.ClaveActual ?? ""))
        {
            return Problemas.Validacion(HttpContext, new Dictionary<string, string[]> { ["claveActual"] = ["Tu clave actual no es correcta."] });
        }
        var problemas = _politica.Problemas(dto.ClaveNueva, conductor.Cedula, conductor.NombreCompleto);
        if (problemas.Count > 0)
        {
            return Problemas.Validacion(HttpContext, new Dictionary<string, string[]> { ["claveNueva"] = problemas.ToArray() });
        }

        // La política del panel (12 caracteres) no aplica: la clave del conductor tiene la suya, ya revisada arriba.
        usuario.PasswordHash = _userManager.PasswordHasher.HashPassword(usuario, dto.ClaveNueva!);
        usuario.FinalizarPasswordTemporal();
        await _userManager.UpdateSecurityStampAsync(usuario); // también guarda el hash

        var sesion = ConfiguracionIdentidad.LeerSesion(User)!.Value;
        await _sesiones.RevocarTodasAsync(usuario.Id, salvo: sesion.Id);
        await SesionConductor.IniciarAsync(HttpContext, SesionConductor.Principal(usuario, conductor, sesion.Id, debeCambiarClave: false));
        ConfiguracionAntiforgery.EmitirTokens(HttpContext, ConfiguracionAntiforgery.NombreCookieJsConductor);
        await _auditoria.RegistrarAparteAsync(AccionesAuditoria.ConductorClaveCambiada, true, usuario.Id, "Conductor",
            conductor.Id.ToString(CultureInfo.InvariantCulture), new { primerIngreso = conCodigo }, cancellationToken);
        return Ok(ADto(conductor, false));
    }

    [HttpPost("salir")]
    [Authorize(Policy = Politicas.SesionConductor)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Salir(CancellationToken cancellationToken)
    {
        if (ConfiguracionIdentidad.LeerSesion(User) is { } sesion) await _sesiones.RevocarAsync(sesion.Id, sesion.UsuarioId);
        await HttpContext.SignOutAsync(SesionConductor.Esquema);
        var usuarioId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : (Guid?)null;
        var conductorId = ConductorId();
        HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity());
        ConfiguracionAntiforgery.EmitirTokens(HttpContext, ConfiguracionAntiforgery.NombreCookieJsConductor);
        await _auditoria.RegistrarAparteAsync(AccionesAuditoria.ConductorSalio, true, usuarioId, "Conductor",
            conductorId?.ToString(CultureInfo.InvariantCulture), cancellationToken: cancellationToken);
        return NoContent();
    }

    /// <summary>Texto de la autorización de datos (Ley 1581) y si ya lo aceptó.</summary>
    [HttpGet("consentimiento")]
    [Authorize(Policy = Politicas.SoloConductor)]
    [ProducesResponseType(typeof(ConsentimientoConductorDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Consentimiento(CancellationToken cancellationToken)
    {
        var c = await _db.Conductores.AsNoTracking().FirstAsync(x => x.Id == ConductorId(), cancellationToken);
        var aceptado = c.VersionConsentimiento == ConsentimientoConductor.Version;
        return Ok(new ConsentimientoConductorDto(ConsentimientoConductor.Version, ConsentimientoConductor.Texto, aceptado,
            aceptado ? c.ConsentimientoAceptadoEn : null));
    }

    /// <summary>Acepta la versión que leyó. Si el texto cambió mientras lo leía, 409: debe leer el nuevo.</summary>
    [HttpPost("consentimiento")]
    [Authorize(Policy = Politicas.SoloConductor)]
    [ProducesResponseType(typeof(SesionConductorDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> AceptarConsentimiento([FromBody] AceptarConsentimientoDto dto, CancellationToken cancellationToken)
    {
        if (dto.Version != ConsentimientoConductor.Version)
        {
            return Problemas.Crear(HttpContext, StatusCodes.Status409Conflict, "Texto actualizado",
                "La autorización cambió mientras la leías. Léela de nuevo, por favor.");
        }
        var conductor = await _db.Conductores.FirstAsync(c => c.Id == ConductorId(), cancellationToken);
        if (conductor.VersionConsentimiento != ConsentimientoConductor.Version)
        {
            conductor.VersionConsentimiento = ConsentimientoConductor.Version;
            conductor.ConsentimientoAceptadoEn = _reloj.GetUtcNow().UtcDateTime;
            _auditoria.Registrar(AccionesAuditoria.ConductorConsentimientoAceptado, true, IdUsuario(), "Conductor",
                conductor.Id.ToString(CultureInfo.InvariantCulture), new { version = conductor.VersionConsentimiento });
            await _db.SaveChangesAsync(cancellationToken);
        }
        return Ok(ADto(conductor, false));
    }

    /// <summary>
    /// Usuario de conductor con esa cédula y su conductor activo. Un usuario del panel nunca coincide: su nombre de
    /// usuario es el correo, y además se exige el rol Conductor.
    /// </summary>
    private async Task<(Usuario? Usuario, Conductor? Conductor)> BuscarAsync(string cedula, CancellationToken ct)
    {
        if (!UsuarioCorreoValidator.EsCedula(cedula)) return (null, null);
        var usuario = await _userManager.FindByNameAsync(cedula);
        if (usuario is null || !UsuarioCorreoValidator.EsUsuarioConductor(usuario) || !await _userManager.IsInRoleAsync(usuario, Roles.Conductor))
            return (null, null);
        var conductor = await _db.Conductores.AsNoTracking().FirstOrDefaultAsync(c => c.UsuarioId == usuario.Id && c.Activo, ct);
        return (usuario, conductor);
    }

    private Task AuditarFalloAsync(Usuario usuario, Conductor conductor, string motivo, CancellationToken ct)
    {
        _log.LogInformation("Ingreso fallido del conductor {ConductorId}: {Motivo}.", conductor.Id, motivo);
        return _auditoria.RegistrarAparteAsync(AccionesAuditoria.ConductorIngresoFallido, false, usuario.Id, "Conductor",
            conductor.Id.ToString(CultureInfo.InvariantCulture), new { motivo }, ct);
    }

    private static SesionConductorDto ADto(Conductor c, bool requiereCambioClave) =>
        new(c.NombreCompleto, c.Codigo, requiereCambioClave, c.VersionConsentimiento != ConsentimientoConductor.Version);

    private ObjectResult Fallido() =>
        Problemas.Crear(HttpContext, StatusCodes.Status401Unauthorized, "No autenticado", MensajeIngresoFallido);

    private int? ConductorId() => SesionConductor.ConductorDe(User);

    private Guid? IdUsuario() => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
}
