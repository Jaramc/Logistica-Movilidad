using System.Globalization;
using System.Security.Claims;
using LogisticaBackend.Configuration;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace LogisticaBackend.Auth;

public static class ConfiguracionIdentidad
{
    public const string NombreCookieSesion = "__Host-logistica";
    public const string NombreCookie2fa = "__Host-logistica-2fa";
    /// <summary>Equipo recordado: evita el código del 2FA, nunca la contraseña.</summary>
    public const string NombreCookieRecordar = "__Host-logistica-recordar";
    public const string NombreProveedorTotp = "LogisticaTotp";

    public static IServiceCollection AddIdentidadLogistica(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<SeguridadOptions>()
            .Bind(configuration.GetSection(SeguridadOptions.SectionName))
            .Validate(s => s.IntervaloValidacionSesion <= TimeSpan.FromMinutes(5),
                "Seguridad:IntervaloValidacionSesion no puede superar 5 minutos.")
            .Validate(s => s.InactividadSesion > TimeSpan.Zero && s.DuracionMaximaSesion >= s.InactividadSesion,
                "Seguridad: la duración máxima de sesión debe ser mayor o igual a la inactividad.")
            .Validate(s => s.DiasRecordarEquipo is >= 1 and <= 90,
                "Seguridad:DiasRecordarEquipo debe estar entre 1 y 90.")
            .Validate(s => s.DiasSesionConductor is >= 1 and <= 90,
                "Seguridad:DiasSesionConductor debe estar entre 1 y 90.")
            .Validate(s => s.VigenciaCodigoConductor > TimeSpan.Zero && s.VigenciaCodigoConductor <= TimeSpan.FromDays(7),
                "Seguridad:VigenciaCodigoConductor debe estar entre 1 segundo y 7 días.")
            .ValidateOnStart();
        var rutaClaves = configuration[$"{SeguridadOptions.SectionName}:{nameof(SeguridadOptions.RutaClavesDataProtection)}"];

        services.AddIdentity<Usuario, IdentityRole<Guid>>(o =>
            {
                // Longitud mínima sin reglas de composición (NIST SP 800-63B).
                o.Password.RequiredLength = 12;
                o.Password.RequiredUniqueChars = 5;
                o.Password.RequireDigit = false;
                o.Password.RequireLowercase = false;
                o.Password.RequireUppercase = false;
                o.Password.RequireNonAlphanumeric = false;

                o.Lockout.MaxFailedAccessAttempts = 5;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
                o.Lockout.AllowedForNewUsers = true;

                // El correo lo valida UsuarioCorreoValidator: obligatorio y único para el panel, ausente para
                // los conductores, que entran con la cédula.
                o.User.RequireUniqueEmail = false;

                // Activa IUserConfirmation: un usuario inactivo no puede iniciar sesión.
                o.SignIn.RequireConfirmedAccount = true;
                o.SignIn.RequireConfirmedEmail = false;
                o.SignIn.RequireConfirmedPhoneNumber = false;

                // TOTP propio: ±30 s y sin reutilización del mismo código.
                o.Tokens.AuthenticatorTokenProvider = NombreProveedorTotp;
            })
            .AddEntityFrameworkStores<AppDbContext>()
            .AddUserStore<UsuarioStore>()
            .AddSignInManager<LogisticaSignInManager>()
            .AddClaimsPrincipalFactory<UsuarioClaimsPrincipalFactory>()
            .AddErrorDescriber<IdentityErrorDescriberEs>()
            .AddPasswordValidator<PasswordProhibidaValidator>()
            .AddUserValidator<UsuarioCorreoValidator>()
            .AddDefaultTokenProviders()
            .AddTokenProvider<TotpSinReutilizacionProvider>(NombreProveedorTotp);

        services.AddScoped<IUserConfirmation<Usuario>, UsuarioActivoConfirmation>();

        var dataProtection = services.AddDataProtection().SetApplicationName("LogisticaBackend");
        if (!string.IsNullOrWhiteSpace(rutaClaves))
        {
            dataProtection.PersistKeysToFileSystem(new DirectoryInfo(rutaClaves));
        }

        services.AddOptions<SecurityStampValidatorOptions>().Configure<IOptions<SeguridadOptions>>((o, seg) =>
        {
            o.ValidationInterval = seg.Value.IntervaloValidacionSesion;
            // Al reconstruir la sesión tras validar el stamp, se conservan los claims de MFA y de la sesión.
            o.OnRefreshingPrincipal = ctx =>
            {
                foreach (var tipo in new[] { ClaimsSeguridad.Amr, ClaimsSeguridad.IdSesion })
                {
                    var claim = ctx.CurrentPrincipal?.FindFirst(tipo);
                    if (claim is not null && ctx.NewPrincipal?.Identity is ClaimsIdentity nueva && !nueva.HasClaim(tipo, claim.Value))
                    {
                        nueva.AddClaim(new Claim(tipo, claim.Value));
                    }
                }
                return Task.CompletedTask;
            };
        });

        services.AddOptions<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme)
            .Configure<IOptions<SeguridadOptions>>((o, seg) =>
        {
            var seguridad = seg.Value;
            ConfigurarCookieSegura(o.Cookie, NombreCookieSesion);
            o.ExpireTimeSpan = seguridad.InactividadSesion;
            o.SlidingExpiration = true;

            o.Events.OnRedirectToLogin = ctx => EscribirProblemaAsync(ctx.HttpContext, StatusCodes.Status401Unauthorized,
                "No autenticado", "Debe iniciar sesión.");
            o.Events.OnRedirectToAccessDenied = ctx => EscribirProblemaAsync(ctx.HttpContext, StatusCodes.Status403Forbidden,
                "Acceso denegado", "No tiene permisos para realizar esta acción.");
            o.Events.OnRedirectToLogout = ctx => { ctx.Response.StatusCode = StatusCodes.Status204NoContent; return Task.CompletedTask; };
            o.Events.OnRedirectToReturnUrl = ctx => { ctx.Response.StatusCode = StatusCodes.Status204NoContent; return Task.CompletedTask; };

            o.Events.OnSigningIn = async ctx =>
            {
                ctx.Properties.IsPersistent = false; // cookie de sesión: se borra al cerrar el navegador
                var ahora = ctx.HttpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
                // RefreshSignInAsync reutiliza las propiedades de la cookie: si ya traen el inicio, es la misma sesión.
                var esNueva = ctx.Properties.Items.TryAdd(ClaimsSeguridad.ItemInicioSesion, ahora.ToString("O", CultureInfo.InvariantCulture));
                await AsignarIdSesionAsync(ctx, esNueva);
            };

            o.Events.OnValidatePrincipal = async ctx =>
            {
                if (SesionExcedeDuracionMaxima(ctx, seguridad.DuracionMaximaSesion))
                {
                    ctx.RejectPrincipal();
                    await ctx.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
                    return;
                }
                var sesiones = ctx.HttpContext.RequestServices.GetRequiredService<SesionesUsuario>();
                if (LeerSesion(ctx.Principal) is not { } sesion
                    || !await sesiones.EsValidaAsync(sesion.Id, sesion.UsuarioId, ctx.HttpContext.RequestAborted))
                {
                    ctx.RejectPrincipal();
                    await ctx.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
                    return;
                }
                await SecurityStampValidator.ValidatePrincipalAsync(ctx);
            };
        });

        // Cookie intermedia entre la contraseña y el código 2FA: corta y con los mismos atributos.
        services.Configure<CookieAuthenticationOptions>(IdentityConstants.TwoFactorUserIdScheme, o =>
        {
            ConfigurarCookieSegura(o.Cookie, NombreCookie2fa);
            o.ExpireTimeSpan = TimeSpan.FromMinutes(5);
        });
        services.AddOptions<CookieAuthenticationOptions>(IdentityConstants.TwoFactorRememberMeScheme)
            .Configure<IOptions<SeguridadOptions>>((o, seg) =>
        {
            var vigencia = TimeSpan.FromDays(seg.Value.DiasRecordarEquipo);
            ConfigurarCookieSegura(o.Cookie, NombreCookieRecordar);
            o.ExpireTimeSpan = vigencia;
            o.SlidingExpiration = false; // los días cuentan desde que se escribió el código, aunque se use a diario
            o.Events.OnValidatePrincipal = ctx => ValidarEquipoRecordadoAsync(ctx, vigencia);
        });
        services.Configure<CookieAuthenticationOptions>(IdentityConstants.ExternalScheme, o =>
            ConfigurarCookieSegura(o.Cookie, "__Host-logistica-externo"));

        SesionConductor.AddSesionConductor(services);

        services.AddAuthorization(Politicas.Registrar);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<CacheSesiones>();
        services.AddScoped<SesionesUsuario>();
        services.AddHostedService<LimpiezaSesionesWorker>();

        return services;
    }

    /// <summary>Id de la sesión y su usuario, o null si la cookie no los trae (p. ej. es anterior a las sesiones revocables).</summary>
    public static (Guid Id, Guid UsuarioId)? LeerSesion(ClaimsPrincipal? principal) =>
        Guid.TryParse(principal?.FindFirstValue(ClaimsSeguridad.IdSesion), out var id)
        && Guid.TryParse(principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var usuarioId)
            ? (id, usuarioId)
            : null;

    private static async Task AsignarIdSesionAsync(CookieSigningInContext ctx, bool esNueva)
    {
        var identidad = (ClaimsIdentity)ctx.Principal!.Identity!;
        var sesiones = ctx.HttpContext.RequestServices.GetRequiredService<SesionesUsuario>();
        var anterior = LeerSesion((await ctx.HttpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme)).Principal);

        Guid id;
        if (!esNueva && anterior is { } actual)
        {
            id = actual.Id;
        }
        else
        {
            // El navegador pierde la cookie anterior al entrar de nuevo: su sesión no debe quedar viva.
            if (anterior is { } vieja) await sesiones.RevocarAsync(vieja.Id, vieja.UsuarioId);
            id = await sesiones.CrearAsync(Guid.Parse(identidad.FindFirst(ClaimTypes.NameIdentifier)!.Value), ctx.HttpContext);
        }
        if (identidad.FindFirst(ClaimsSeguridad.IdSesion) is { } sobrante) identidad.RemoveClaim(sobrante);
        identidad.AddClaim(new Claim(ClaimsSeguridad.IdSesion, id.ToString()));
    }

    /// <summary>
    /// Reemplaza el validador de Identity para esta cookie, por dos motivos: el suyo solo compara el security stamp
    /// cada <c>IntervaloValidacionSesion</c> (cambiar la contraseña tardaría hasta 5 minutos en invalidar el recuerdo),
    /// y al rechazarla cierra también la sesión abierta. Aquí se compara siempre y solo se descarta el recuerdo.
    /// </summary>
    private static async Task ValidarEquipoRecordadoAsync(CookieValidatePrincipalContext ctx, TimeSpan vigencia)
    {
        var servicios = ctx.HttpContext.RequestServices;
        var ahora = servicios.GetRequiredService<TimeProvider>().GetUtcNow();
        // También con la vigencia actual: si se reduce en la configuración, aplica a los equipos ya recordados.
        var vigente = ctx.Properties.IssuedUtc is { } emitida && ahora - emitida < vigencia;
        if (!vigente || await servicios.GetRequiredService<SignInManager<Usuario>>().ValidateTwoFactorSecurityStampAsync(ctx.Principal) is null)
        {
            ctx.RejectPrincipal();
        }
    }

    private static void ConfigurarCookieSegura(CookieBuilder cookie, string nombre)
    {
        cookie.Name = nombre;
        cookie.HttpOnly = true;
        cookie.SecurePolicy = CookieSecurePolicy.Always;
        cookie.SameSite = SameSiteMode.Strict;
        cookie.Path = "/"; // requisito del prefijo __Host-
        cookie.Domain = null;
        cookie.IsEssential = true;
    }

    private static bool SesionExcedeDuracionMaxima(CookieValidatePrincipalContext ctx, TimeSpan maximo)
    {
        if (!ctx.Properties.Items.TryGetValue(ClaimsSeguridad.ItemInicioSesion, out var valor)
            || !DateTimeOffset.TryParse(valor, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var inicio))
        {
            return true; // sin marca de inicio no se acepta la sesión
        }
        var ahora = ctx.HttpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
        return ahora - inicio > maximo;
    }

    private static async Task EscribirProblemaAsync(HttpContext http, int status, string titulo, string detalle)
    {
        http.Response.StatusCode = status;
        var servicio = http.RequestServices.GetRequiredService<IProblemDetailsService>();
        await servicio.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = http,
            ProblemDetails = new ProblemDetails { Status = status, Title = titulo, Detail = detalle }
        });
    }
}
