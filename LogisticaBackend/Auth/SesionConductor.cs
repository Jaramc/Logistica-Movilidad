using System.Security.Claims;
using LogisticaBackend.Configuration;
using LogisticaBackend.Domain.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace LogisticaBackend.Auth;

/// <summary>
/// Sesión del conductor en la app web. Es un esquema de cookie aparte (<see cref="Esquema"/>, cookie
/// <see cref="NombreCookie"/>): el panel nunca la lee, porque su esquema por defecto es el de Identity, y la API del
/// conductor solo acepta esta (política <see cref="Politicas.SoloConductor"/>).
/// <list type="bullet">
/// <item>Deslizante, de <see cref="SeguridadOptions.DiasSesionConductor"/> días, y persistente: sobrevive a cerrar la app.</item>
/// <item>Cada petición revisa la fila de <c>sesiones_usuario</c>: quitar el acceso o desactivar al conductor la cierra en la siguiente.</item>
/// <item>Con el código temporal, la sesión es limitada (<see cref="ClaimsSeguridad.DebeCambiarPassword"/>): solo sirve para cambiar la clave.</item>
/// </list>
/// </summary>
public static class SesionConductor
{
    public const string Esquema = "Conductor";
    public const string NombreCookie = "__Host-logistica-conductor";
    public const string PrefijoRutas = "/api/conductor";

    public static void AddSesionConductor(IServiceCollection services)
    {
        services.AddAuthentication().AddCookie(Esquema, _ => { });
        services.AddOptions<CookieAuthenticationOptions>(Esquema).Configure<IOptions<SeguridadOptions>>((o, seg) =>
        {
            o.Cookie.Name = NombreCookie;
            o.Cookie.HttpOnly = true;
            o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.Cookie.Path = "/"; // requisito del prefijo __Host-
            o.Cookie.Domain = null;
            o.Cookie.IsEssential = true;
            o.ExpireTimeSpan = TimeSpan.FromDays(seg.Value.DiasSesionConductor);
            o.SlidingExpiration = true;

            o.Events.OnRedirectToLogin = ctx => EscribirProblemaAsync(ctx.HttpContext, StatusCodes.Status401Unauthorized,
                "No autenticado", "Tu sesión se cerró. Vuelve a entrar con tu cédula y tu clave.");
            o.Events.OnRedirectToAccessDenied = ctx => EscribirProblemaAsync(ctx.HttpContext, StatusCodes.Status403Forbidden,
                "Acceso denegado", "No puedes hacer esto desde la app.");
            o.Events.OnRedirectToLogout = ctx => { ctx.Response.StatusCode = StatusCodes.Status204NoContent; return Task.CompletedTask; };
            o.Events.OnRedirectToReturnUrl = ctx => { ctx.Response.StatusCode = StatusCodes.Status204NoContent; return Task.CompletedTask; };

            o.Events.OnValidatePrincipal = async ctx =>
            {
                var sesiones = ctx.HttpContext.RequestServices.GetRequiredService<SesionesUsuario>();
                if (!ctx.Principal!.IsInRole(Roles.Conductor)
                    || ConductorDe(ctx.Principal) is null
                    || ConfiguracionIdentidad.LeerSesion(ctx.Principal) is not { } sesion
                    || !await sesiones.EsValidaAsync(sesion.Id, sesion.UsuarioId, ctx.HttpContext.RequestAborted))
                {
                    ctx.RejectPrincipal();
                    await ctx.HttpContext.SignOutAsync(Esquema);
                }
            };
        });
    }

    /// <summary>
    /// En las rutas de la API del conductor, la sesión del conductor reemplaza a la del panel antes del límite de
    /// peticiones (que cuenta por usuario) y del antiforgery (que liga el token al usuario). En cualquier otra ruta
    /// la cookie del conductor se ignora: el panel nunca la ve.
    /// </summary>
    public static IApplicationBuilder UseSesionConductor(this IApplicationBuilder app) => app.Use(async (http, siguiente) =>
    {
        if (http.Request.Path.StartsWithSegments(PrefijoRutas))
        {
            var resultado = await http.AuthenticateAsync(Esquema);
            http.User = resultado.Succeeded && resultado.Principal is { } principal ? principal : new ClaimsPrincipal(new ClaimsIdentity());
        }
        await siguiente(http);
    });

    public static int? ConductorDe(ClaimsPrincipal? principal) =>
        int.TryParse(principal?.FindFirstValue(ClaimsSeguridad.ConductorId), out var id) ? id : null;

    /// <summary>Claims de la sesión: usuario, rol, conductor, fila de sesión y, con el código temporal, la marca de cambio de clave.</summary>
    public static ClaimsPrincipal Principal(Usuario usuario, Conductor conductor, Guid idSesion, bool debeCambiarClave)
    {
        var identidad = new ClaimsIdentity(Esquema, ClaimTypes.Name, ClaimTypes.Role);
        identidad.AddClaim(new Claim(ClaimTypes.NameIdentifier, usuario.Id.ToString()));
        identidad.AddClaim(new Claim(ClaimTypes.Name, usuario.UserName!));
        identidad.AddClaim(new Claim(ClaimTypes.Role, Roles.Conductor));
        identidad.AddClaim(new Claim(ClaimsSeguridad.ConductorId, conductor.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        identidad.AddClaim(new Claim(ClaimsSeguridad.NombreCompleto, conductor.NombreCompleto));
        identidad.AddClaim(new Claim(ClaimsSeguridad.IdSesion, idSesion.ToString()));
        if (debeCambiarClave) identidad.AddClaim(new Claim(ClaimsSeguridad.DebeCambiarPassword, "true"));
        return new ClaimsPrincipal(identidad);
    }

    /// <summary>Escribe la cookie y deja la sesión en la petición actual (el token antiforgery nuevo se liga a ella).</summary>
    public static async Task IniciarAsync(HttpContext http, ClaimsPrincipal principal)
    {
        await http.SignInAsync(Esquema, principal, new AuthenticationProperties { IsPersistent = true, AllowRefresh = true });
        http.User = principal;
    }

    private static async Task EscribirProblemaAsync(HttpContext http, int status, string titulo, string detalle)
    {
        http.Response.StatusCode = status;
        await http.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
        {
            HttpContext = http,
            ProblemDetails = new ProblemDetails { Status = status, Title = titulo, Detail = detalle },
        });
    }
}
