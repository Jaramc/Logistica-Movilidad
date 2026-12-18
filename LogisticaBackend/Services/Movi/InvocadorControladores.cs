using System.Linq.Expressions;
using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace LogisticaBackend.Services.Movi;

/// <summary>Lo que devolvió una acción del panel invocada por Movi.</summary>
public sealed record ResultadoAccion(int Estado, object? Valor)
{
    public bool Exito => Estado is >= 200 and < 300;
}

/// <summary>
/// Las herramientas de Movi no consultan la base: llaman a las mismas acciones de los controladores que usa
/// el panel, con la sesión de la persona que conversa. Antes se exige la misma política de autorización
/// que declara la acción, leída de su atributo [Authorize], así Movi nunca ve ni hace más que la persona.
/// </summary>
public sealed class InvocadorControladores
{
    private readonly IHttpContextAccessor _http;
    private readonly IAuthorizationService _autorizacion;

    public InvocadorControladores(IHttpContextAccessor http, IAuthorizationService autorizacion)
    {
        _http = http;
        _autorizacion = autorizacion;
    }

    private HttpContext Http => _http.HttpContext ?? throw new InvalidOperationException("Movi solo funciona dentro de una petición.");

    /// <summary>¿La persona cumple la política de la acción? Sirve para no ofrecer acciones que no podría confirmar.</summary>
    public async Task<bool> PuedeAsync<TControlador>(Expression<Func<TControlador, Task<IActionResult>>> accion)
        where TControlador : ControllerBase
    {
        var politica = PoliticaDe(MetodoDe(accion));
        return (await _autorizacion.AuthorizeAsync(Http.User, politica)).Succeeded;
    }

    public async Task<ResultadoAccion> InvocarAsync<TControlador>(Expression<Func<TControlador, Task<IActionResult>>> accion)
        where TControlador : ControllerBase
    {
        if (!await PuedeAsync(accion)) return new ResultadoAccion(StatusCodes.Status403Forbidden, null);

        var http = Http;
        var controlador = ActivatorUtilities.CreateInstance<TControlador>(http.RequestServices);
        controlador.ControllerContext = new ControllerContext { HttpContext = http };
        var resultado = await accion.Compile()(controlador);
        return resultado switch
        {
            ObjectResult o => new ResultadoAccion(o.StatusCode ?? StatusCodes.Status200OK, o.Value),
            IStatusCodeActionResult s => new ResultadoAccion(s.StatusCode ?? StatusCodes.Status200OK, null),
            _ => new ResultadoAccion(StatusCodes.Status200OK, null),
        };
    }

    private static MethodInfo MetodoDe<TControlador>(Expression<Func<TControlador, Task<IActionResult>>> accion) =>
        (accion.Body as MethodCallExpression)?.Method
        ?? throw new ArgumentException("La expresión debe ser una llamada a una acción del controlador.", nameof(accion));

    /// <summary>Política explícita de la acción (todas la tienen: ProteccionEndpointsTests lo exige).</summary>
    public static string PoliticaDe(MethodInfo metodo) =>
        metodo.GetCustomAttributes<AuthorizeAttribute>().Select(a => a.Policy).FirstOrDefault(p => p is not null)
        ?? metodo.DeclaringType!.GetCustomAttributes<AuthorizeAttribute>().Select(a => a.Policy).FirstOrDefault(p => p is not null)
        ?? throw new InvalidOperationException($"La acción {metodo.Name} no declara una política.");
}
