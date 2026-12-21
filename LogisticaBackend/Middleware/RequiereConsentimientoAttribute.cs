using LogisticaBackend.Auth;
using LogisticaBackend.Data;
using LogisticaBackend.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace LogisticaBackend.Middleware;

/// <summary>
/// La API del conductor responde 403 con el código <see cref="ConsentimientoConductor.CodigoPendiente"/> mientras
/// el conductor no haya aceptado la versión vigente de la autorización de datos (Ley 1581). Se revisa en la base en
/// cada petición (no en la cookie), así que una versión nueva del texto aplica de inmediato.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class RequiereConsentimientoAttribute : Attribute, IFilterFactory
{
    public bool IsReusable => false;

    public IFilterMetadata CreateInstance(IServiceProvider serviceProvider) =>
        new Filtro(serviceProvider.GetRequiredService<AppDbContext>());

    public const string Mensaje = "Antes de usar la app, lee y acepta la autorización para el tratamiento de tus datos.";

    private sealed class Filtro(AppDbContext db) : IAsyncAuthorizationFilter
    {
        public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
        {
            // Sin sesión de conductor, decide la política (401/403); este filtro no agrega nada.
            if (SesionConductor.ConductorDe(context.HttpContext.User) is not { } conductorId) return;
            var aceptado = await db.Conductores.AsNoTracking()
                .AnyAsync(c => c.Id == conductorId && c.VersionConsentimiento == ConsentimientoConductor.Version, context.HttpContext.RequestAborted);
            if (aceptado) return;

            var resultado = Problemas.Crear(context.HttpContext, StatusCodes.Status403Forbidden, "Falta tu autorización", Mensaje);
            ((ProblemDetails)resultado.Value!).Extensions["codigo"] = ConsentimientoConductor.CodigoPendiente;
            context.Result = resultado;
        }
    }
}
