using Microsoft.AspNetCore.Authorization;

namespace LogisticaBackend.Auth;

/// <summary>
/// Políticas de autorización. Todo está cerrado por defecto: la FallbackPolicy exige
/// sesión completa (segundo factor y contraseña definitiva) en cualquier endpoint sin atributo.
/// Las del panel exigen además un rol del panel, y las del conductor, el esquema y el rol del conductor:
/// una sesión nunca cumple las políticas de la otra.
/// </summary>
public static class Politicas
{
    /// <summary>Sesión iniciada aunque falte configurar 2FA o cambiar la contraseña.
    /// Solo para: me, logout, cambiar-password, 2fa/configurar, 2fa/verificar.</summary>
    public const string SesionIniciada = nameof(SesionIniciada);

    /// <summary>Sesión completa sin importar el rol del panel: lo que cada persona hace sobre su propia cuenta
    /// (p. ej. regenerar sus códigos de recuperación). Es la misma regla de la FallbackPolicy, pero explícita.</summary>
    public const string SesionCompletaCualquierRol = nameof(SesionCompletaCualquierRol);

    public const string PuedeLeer = nameof(PuedeLeer);
    public const string PuedeRevisar = nameof(PuedeRevisar);
    public const string SoloAdministrador = nameof(SoloAdministrador);

    /// <summary>App del conductor con la sesión completa: clave definitiva. El consentimiento lo revisa
    /// <see cref="Middleware.RequiereConsentimientoAttribute"/>.</summary>
    public const string SoloConductor = nameof(SoloConductor);

    /// <summary>App del conductor, también con la sesión limitada del código temporal: solo para cambiar la clave,
    /// salir y consultar la sesión.</summary>
    public const string SesionConductor = nameof(SesionConductor);

    /// <summary>Requisitos de una sesión completa del panel: autenticado, con un rol del panel, con MFA y sin contraseña temporal.</summary>
    public static AuthorizationPolicyBuilder SesionCompleta(this AuthorizationPolicyBuilder p) =>
        p.RequireAuthenticatedUser()
         .RequireRole(Roles.Todos)
         .RequireClaim(ClaimsSeguridad.Amr, ClaimsSeguridad.AmrMfa)
         .RequireAssertion(ctx => !ctx.User.HasClaim(ClaimsSeguridad.DebeCambiarPassword, "true"));

    private static AuthorizationPolicyBuilder Conductor(this AuthorizationPolicyBuilder p) =>
        p.AddAuthenticationSchemes(Auth.SesionConductor.Esquema)
         .RequireAuthenticatedUser()
         .RequireRole(Roles.Conductor)
         .RequireClaim(ClaimsSeguridad.ConductorId)
         .RequireClaim(ClaimsSeguridad.IdSesion);

    public static void Registrar(AuthorizationOptions opciones)
    {
        opciones.FallbackPolicy = new AuthorizationPolicyBuilder().SesionCompleta().Build();
        opciones.DefaultPolicy = opciones.FallbackPolicy;

        opciones.AddPolicy(SesionIniciada, p => p.RequireAuthenticatedUser().RequireRole(Roles.Todos));
        opciones.AddPolicy(SesionCompletaCualquierRol, p => p.SesionCompleta());

        opciones.AddPolicy(PuedeLeer, p => p.SesionCompleta()
            .RequireRole(Roles.Administrador, Roles.Revisor, Roles.Consulta));
        opciones.AddPolicy(PuedeRevisar, p => p.SesionCompleta()
            .RequireRole(Roles.Administrador, Roles.Revisor));
        opciones.AddPolicy(SoloAdministrador, p => p.SesionCompleta()
            .RequireRole(Roles.Administrador));

        opciones.AddPolicy(SoloConductor, p => p.Conductor()
            .RequireAssertion(ctx => !ctx.User.HasClaim(ClaimsSeguridad.DebeCambiarPassword, "true")));
        opciones.AddPolicy(SesionConductor, p => p.Conductor());
    }
}
