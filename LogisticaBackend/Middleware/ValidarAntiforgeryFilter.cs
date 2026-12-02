using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace LogisticaBackend.Middleware;

/// <summary>
/// Exige el token antiforgery (encabezado X-XSRF-TOKEN) en todo POST, PUT, PATCH y DELETE,
/// incluido el login. Responde 400 con ProblemDetails en español.
/// </summary>
public sealed class ValidarAntiforgeryFilter : IAsyncAuthorizationFilter
{
    private static readonly HashSet<string> MetodosSeguros = new(StringComparer.OrdinalIgnoreCase)
    {
        HttpMethods.Get, HttpMethods.Head, HttpMethods.Options, HttpMethods.Trace
    };

    private readonly IAntiforgery _antiforgery;
    private readonly ILogger<ValidarAntiforgeryFilter> _logger;
    private readonly IHostEnvironment _entorno;

    public ValidarAntiforgeryFilter(IAntiforgery antiforgery, ILogger<ValidarAntiforgeryFilter> logger, IHostEnvironment entorno)
    {
        _antiforgery = antiforgery;
        _logger = logger;
        _entorno = entorno;
    }

    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        if (MetodosSeguros.Contains(context.HttpContext.Request.Method))
        {
            return;
        }

        // El controlador de soporte E2E lo protege su propio secreto. Las dos condiciones: el atributo
        // solo no basta (un controlador marcado por error en Production sigue exigiendo el token).
        if (E2E.EntornoE2E.Es(_entorno)
            && context.ActionDescriptor.EndpointMetadata.OfType<E2E.SoloEntornoE2EAttribute>().Any())
        {
            return;
        }

        try
        {
            await _antiforgery.ValidateRequestAsync(context.HttpContext);
        }
        catch (AntiforgeryValidationException)
        {
            _logger.LogWarning("Token antiforgery ausente o inválido en {Metodo} {Ruta}.",
                context.HttpContext.Request.Method, context.HttpContext.Request.Path);
            context.Result = Problemas.Crear(context.HttpContext, StatusCodes.Status400BadRequest,
                "Solicitud rechazada", "Falta el token de seguridad o expiró. Recargue la página e intente de nuevo.");
        }
    }
}
