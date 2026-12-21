using System.Globalization;
using System.Security.Claims;
using LogisticaBackend.Auth;
using LogisticaBackend.Configuration;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.DTOs;
using LogisticaBackend.Middleware;
using LogisticaBackend.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace LogisticaBackend.Controllers;

/// <summary>
/// Acceso de un conductor a la app web. Lo da la oficina (solo un Administrador): no hay registro público.
/// "Crear acceso" crea el usuario (cédula, sin correo, rol Conductor) y un código temporal de un solo uso que se
/// muestra una sola vez y vence; si ya tenía acceso, lo restablece con un código nuevo y cierra sus sesiones.
/// "Quitar acceso" desactiva el usuario y cierra sus sesiones. La auditoría guarda quién y cuándo, nunca el código.
/// </summary>
[ApiController]
[Route("api/conductores/{id:int}/acceso")]
[Authorize(Policy = Politicas.SoloAdministrador)]
[Produces("application/json")]
public class AccesoConductoresController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly UserManager<Usuario> _userManager;
    private readonly SesionesUsuario _sesiones;
    private readonly IAuditoriaService _auditoria;
    private readonly TimeProvider _reloj;
    private readonly SeguridadOptions _seguridad;

    public AccesoConductoresController(AppDbContext db, UserManager<Usuario> userManager, SesionesUsuario sesiones,
        IAuditoriaService auditoria, TimeProvider reloj, IOptions<SeguridadOptions> seguridad)
    {
        _db = db;
        _userManager = userManager;
        _sesiones = sesiones;
        _auditoria = auditoria;
        _reloj = reloj;
        _seguridad = seguridad.Value;
    }

    [HttpPost]
    [ProducesResponseType(typeof(AccesoConductorCreadoDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Crear(int id, CancellationToken cancellationToken)
    {
        var conductor = await _db.Conductores.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (conductor is null) return NoEncontrado();
        if (!conductor.Activo)
        {
            return Problemas.Crear(HttpContext, StatusCodes.Status409Conflict, "Conductor inactivo",
                "El conductor está inactivo. Actívelo antes de darle acceso a la app.");
        }

        var ahora = _reloj.GetUtcNow().UtcDateTime;
        var codigo = CodigoTemporalConductor.Generar();
        Usuario? usuario;
        bool restablecido;
        await using (var transaccion = await _db.Database.BeginTransactionAsync(cancellationToken))
        {
            usuario = conductor.UsuarioId is { } uid ? await _userManager.FindByIdAsync(uid.ToString()) : null;
            restablecido = usuario is not null;
            if (usuario is null)
            {
                if (await _userManager.FindByNameAsync(conductor.Cedula) is not null)
                {
                    return Problemas.Crear(HttpContext, StatusCodes.Status409Conflict, "Cédula en uso",
                        "Ya existe un usuario con esa cédula. Revise que el conductor no esté repetido.");
                }
                usuario = new Usuario
                {
                    UserName = conductor.Cedula,
                    Email = null,
                    NombreCompleto = conductor.NombreCompleto,
                    Activo = true,
                    LockoutEnabled = true,
                    CreadoEn = ahora,
                };
                var creado = await _userManager.CreateAsync(usuario);
                if (!creado.Succeeded) return ErrorIdentidad(creado);
                var rol = await _userManager.AddToRoleAsync(usuario, Roles.Conductor);
                if (!rol.Succeeded) return ErrorIdentidad(rol);
                conductor.UsuarioId = usuario.Id;
                await _db.SaveChangesAsync(cancellationToken);
            }

            // El código se guarda como la contraseña de Identity: solo su hash. Un solo uso y con vencimiento.
            usuario.NombreCompleto = conductor.NombreCompleto;
            usuario.Activo = true;
            usuario.PasswordHash = _userManager.PasswordHasher.HashPassword(usuario, codigo);
            usuario.IniciarPasswordTemporal(ahora, _seguridad.VigenciaCodigoConductor);
            usuario.LockoutEnd = null;
            usuario.AccessFailedCount = 0;
            var guardado = await _userManager.UpdateSecurityStampAsync(usuario);
            if (!guardado.Succeeded) return ErrorIdentidad(guardado);
            await _sesiones.RevocarTodasAsync(usuario.Id);

            _auditoria.Registrar(restablecido ? AccionesAuditoria.ConductorAccesoRestablecido : AccionesAuditoria.ConductorAccesoCreado, true,
                IdActual(), "Conductor", conductor.Id.ToString(CultureInfo.InvariantCulture),
                new { usuarioId = usuario.Id, venceEn = usuario.PasswordTemporalExpiraEn });
            await _db.SaveChangesAsync(cancellationToken);
            await transaccion.CommitAsync(cancellationToken);
        }
        _sesiones.OlvidarCache();

        Response.Headers[HeaderNames.CacheControl] = "no-store";
        return Ok(new AccesoConductorCreadoDto(conductor.Id, conductor.Cedula, codigo, usuario.PasswordTemporalExpiraEn!.Value, restablecido));
    }

    [HttpDelete]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Quitar(int id, CancellationToken cancellationToken)
    {
        var conductor = await _db.Conductores.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (conductor is null) return NoEncontrado();
        if (conductor.UsuarioId is null) return NoContent();

        await QuitarAsync(_db, _userManager, _sesiones, _auditoria, conductor, IdActual(), "quitado", cancellationToken);
        return NoContent();
    }

    /// <summary>
    /// Desactiva el usuario de la app y revoca sus sesiones: la siguiente petición del celular ya no pasa. Lo usan
    /// "Quitar acceso" y la desactivación del conductor.
    /// </summary>
    internal static async Task QuitarAsync(AppDbContext db, UserManager<Usuario> userManager, SesionesUsuario sesiones,
        IAuditoriaService auditoria, Conductor conductor, Guid? actor, string motivo, CancellationToken ct)
    {
        if (conductor.UsuarioId is not { } uid || await userManager.FindByIdAsync(uid.ToString()) is not { } usuario) return;
        usuario.Activo = false;
        await userManager.UpdateSecurityStampAsync(usuario);
        await sesiones.RevocarTodasAsync(usuario.Id);
        auditoria.Registrar(AccionesAuditoria.ConductorAccesoQuitado, true, actor, "Conductor", conductor.Id.ToString(CultureInfo.InvariantCulture),
            new { usuarioId = usuario.Id, motivo });
        await db.SaveChangesAsync(ct);
        sesiones.OlvidarCache();
    }

    private ObjectResult ErrorIdentidad(IdentityResult r) =>
        Problemas.Crear(HttpContext, StatusCodes.Status409Conflict, "No se pudo crear el acceso",
            string.Join(" ", r.Errors.Select(e => e.Description)));

    private ObjectResult NoEncontrado() =>
        Problemas.Crear(HttpContext, StatusCodes.Status404NotFound, "No encontrado", "El conductor no existe.");

    private Guid? IdActual() => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
}
