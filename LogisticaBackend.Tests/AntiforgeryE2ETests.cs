using LogisticaBackend.E2E;
using LogisticaBackend.Middleware;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;

namespace LogisticaBackend.Tests;

/// <summary>
/// La excepción del filtro antiforgery para el controlador de soporte E2E exige las dos condiciones:
/// el atributo [SoloEntornoE2E] y el entorno exactamente "E2E". Un controlador cualquiera marcado
/// con el atributo en Production sigue exigiendo el token.
/// </summary>
public class AntiforgeryE2ETests
{
    [Theory]
    [InlineData("Production", true)]
    [InlineData("Development", true)]
    [InlineData("e2e", true)]   // no es exactamente "E2E"
    [InlineData("E2E", false)]
    public async Task PostSinToken_ConElAtributo_SoloSeOmiteEnE2E(string entorno, bool exigeToken)
    {
        var resultado = await EjecutarAsync(entorno, conAtributo: true);

        if (exigeToken)
        {
            resultado.ShouldBeOfType<ObjectResult>().StatusCode.ShouldBe(StatusCodes.Status400BadRequest);
        }
        else
        {
            resultado.ShouldBeNull();
        }
    }

    [Fact]
    public async Task PostSinToken_EnE2ESinElAtributo_ExigeElToken()
    {
        var resultado = await EjecutarAsync("E2E", conAtributo: false);
        resultado.ShouldBeOfType<ObjectResult>().StatusCode.ShouldBe(StatusCodes.Status400BadRequest);
    }

    private static async Task<IActionResult?> EjecutarAsync(string entorno, bool conAtributo)
    {
        var servicios = new ServiceCollection().AddLogging().AddAntiforgery();
        servicios.AddMvcCore(); // ProblemDetailsFactory, como en la app
        var proveedor = servicios.BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = proveedor };
        http.Request.Method = HttpMethods.Post;
        http.Request.Path = "/api/cualquiera";

        // Un controlador cualquiera (no el de soporte) marcado con el atributo.
        var descriptor = new ActionDescriptor
        {
            EndpointMetadata = conAtributo ? [new SoloEntornoE2EAttribute()] : [],
        };
        var contexto = new AuthorizationFilterContext(new ActionContext(http, new RouteData(), descriptor), new List<IFilterMetadata>());
        var filtro = new ValidarAntiforgeryFilter(proveedor.GetRequiredService<IAntiforgery>(),
            NullLogger<ValidarAntiforgeryFilter>.Instance, new EntornoFalso(entorno));

        await filtro.OnAuthorizationAsync(contexto);
        return contexto.Result;
    }

    private sealed class EntornoFalso(string nombre) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = nombre;
        public string ApplicationName { get; set; } = "LogisticaBackend";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
