using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;

namespace LogisticaBackend.E2E;

/// <summary>Marca el controlador de soporte E2E: la validación antiforgery lo omite (lo protege el secreto).</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class SoloEntornoE2EAttribute : Attribute;

/// <summary>
/// Primer filtro del controlador de soporte: exige el encabezado <see cref="EntornoE2E.EncabezadoSecreto"/>
/// con el secreto de la variable de entorno (comparación de tiempo constante) y una conexión desde
/// este equipo. Si no, 404: no se revela que la ruta existe.
/// </summary>
public sealed class FiltroSecretoE2E(IOptions<OpcionesE2E> opciones, IHostEnvironment entorno, ILogger<FiltroSecretoE2E> log)
    : IAsyncAuthorizationFilter
{
    public Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var http = context.HttpContext;
        var esperado = opciones.Value.Secreto;
        var recibido = http.Request.Headers[EntornoE2E.EncabezadoSecreto].ToString();
        // La IP es null solo en el servidor de pruebas en memoria (TestServer).
        var local = http.Connection.RemoteIpAddress is not { } ip || System.Net.IPAddress.IsLoopback(ip);

        if (!EntornoE2E.Es(entorno) || !local || esperado.Length < EntornoE2E.LongitudMinimaSecreto || !Iguales(esperado, recibido))
        {
            log.LogWarning("Petición rechazada al controlador de soporte E2E: {Metodo} {Ruta}.", http.Request.Method, http.Request.Path);
            context.Result = new NotFoundResult();
        }
        return Task.CompletedTask;
    }

    private static bool Iguales(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(a)), SHA256.HashData(Encoding.UTF8.GetBytes(b)));
}
