using System.Diagnostics;
using System.Net;
using LogisticaBackend.SharePoint;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace LogisticaBackend.Tests.SharePoint;

/// <summary>Bloque 4 de la fase 2: reintentos y tiempos límite de las llamadas a SharePoint.</summary>
public class ResilienciaSharePointTests
{
    private static readonly ResilienciaSharePointOptions Rapida = new()
    {
        MaxReintentos = 3,
        EsperaBase = TimeSpan.FromMilliseconds(10),
        TiempoLimiteIntento = TimeSpan.FromMilliseconds(500),
        TiempoLimiteTotal = TimeSpan.FromSeconds(20),
    };

    /// <summary>HttpClient armado igual que en producción (IHttpClientFactory + AddResilienceHandler), con el manejador falso al final.</summary>
    private static HttpClient Cliente(ManejadorHttpFalso manejador, ResilienciaSharePointOptions? opciones = null)
    {
        var servicios = new ServiceCollection();
        servicios.AddHttpClient("sp", c => c.BaseAddress = new Uri("https://contoso.sharepoint.com/"))
            .ConfigurePrimaryHttpMessageHandler(() => manejador)
            .AddResilienceHandler("sp", b => ResilienciaSharePoint.Configurar(b, opciones ?? Rapida));
        return servicios.BuildServiceProvider().GetRequiredService<IHttpClientFactory>().CreateClient("sp");
    }

    [Fact]
    public async Task Error429_RespetaRetryAfterYReintenta()
    {
        var manejador = new ManejadorHttpFalso(
            () => ManejadorHttpFalso.Codigo(HttpStatusCode.TooManyRequests, TimeSpan.FromSeconds(1)),
            () => ManejadorHttpFalso.Json("{}"));

        var reloj = Stopwatch.StartNew();
        var r = await Cliente(manejador).GetAsync("x");

        r.StatusCode.ShouldBe(HttpStatusCode.OK);
        manejador.Peticiones.Count.ShouldBe(2);
        reloj.Elapsed.ShouldBeGreaterThan(TimeSpan.FromMilliseconds(900)); // esperó lo que pidió el servicio, no los 10 ms base
    }

    [Fact]
    public async Task Error503_Reintenta()
    {
        var manejador = new ManejadorHttpFalso(
            () => ManejadorHttpFalso.Codigo(HttpStatusCode.ServiceUnavailable),
            () => ManejadorHttpFalso.Codigo(HttpStatusCode.ServiceUnavailable),
            () => ManejadorHttpFalso.Json("{}"));

        (await Cliente(manejador).GetAsync("x")).StatusCode.ShouldBe(HttpStatusCode.OK);
        manejador.Peticiones.Count.ShouldBe(3);
    }

    [Fact]
    public async Task ErrorPersistente_SeRindeTrasElMaximoDeReintentos()
    {
        var manejador = new ManejadorHttpFalso(() => ManejadorHttpFalso.Codigo(HttpStatusCode.InternalServerError));
        (await Cliente(manejador).GetAsync("x")).StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        manejador.Peticiones.Count.ShouldBe(1 + Rapida.MaxReintentos);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task ErrorDelCliente_NoReintenta(HttpStatusCode codigo)
    {
        var manejador = new ManejadorHttpFalso(() => ManejadorHttpFalso.Codigo(codigo));
        (await Cliente(manejador).GetAsync("x")).StatusCode.ShouldBe(codigo);
        manejador.Peticiones.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Post_Error500_NoReintentaParaNoDuplicar()
    {
        var manejador = new ManejadorHttpFalso(() => ManejadorHttpFalso.Codigo(HttpStatusCode.InternalServerError));
        (await Cliente(manejador).PostAsync("x", new StringContent("{}"))).StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        manejador.Peticiones.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Post_Error429_SiReintentaYReenviaElCuerpo()
    {
        var manejador = new ManejadorHttpFalso(
            () => ManejadorHttpFalso.Codigo(HttpStatusCode.TooManyRequests, TimeSpan.Zero),
            () => ManejadorHttpFalso.Json("{}", HttpStatusCode.Created));

        (await Cliente(manejador).PostAsync("x", new StringContent("""{"Title":"JYP108"}"""))).StatusCode.ShouldBe(HttpStatusCode.Created);
        manejador.Peticiones.Count.ShouldBe(2);
        manejador.Peticiones[1].Cuerpo.ShouldBe("""{"Title":"JYP108"}""");
    }

    [Fact]
    public async Task Patch_Error502_Reintenta()
    {
        var manejador = new ManejadorHttpFalso(
            () => ManejadorHttpFalso.Codigo(HttpStatusCode.BadGateway),
            () => ManejadorHttpFalso.Json("{}"));
        (await Cliente(manejador).PatchAsync("x", new StringContent("{}"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        manejador.Peticiones.Count.ShouldBe(2);
    }

    [Fact]
    public async Task IntentoLento_SeCortaPorTiempoLimiteYSeReintenta()
    {
        var manejador = new ManejadorHttpFalso(async (_, n) =>
        {
            if (n == 0) await Task.Delay(TimeSpan.FromSeconds(10));
            return ManejadorHttpFalso.Json("{}");
        });

        var reloj = Stopwatch.StartNew();
        (await Cliente(manejador).GetAsync("x")).StatusCode.ShouldBe(HttpStatusCode.OK);
        manejador.Peticiones.Count.ShouldBe(2);
        reloj.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task TiempoLimiteTotal_CortaAunqueQuedenReintentos()
    {
        var opciones = new ResilienciaSharePointOptions
        {
            MaxReintentos = 10, EsperaBase = TimeSpan.FromMilliseconds(10),
            TiempoLimiteIntento = TimeSpan.FromMilliseconds(200), TiempoLimiteTotal = TimeSpan.FromMilliseconds(700),
        };
        var manejador = new ManejadorHttpFalso(async (_, _) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10));
            return ManejadorHttpFalso.Json("{}");
        });

        await Should.ThrowAsync<Polly.Timeout.TimeoutRejectedException>(() => Cliente(manejador, opciones).GetAsync("x"));
        manejador.Peticiones.Count.ShouldBeLessThan(11);
    }

    [Fact]
    public void DebeReintentar_ExcepcionDeRed_SoloSiNoEsPost()
    {
        var red = Polly.Outcome.FromException<HttpResponseMessage>(new HttpRequestException("sin conexión"));
        ResilienciaSharePoint.DebeReintentar(red, HttpMethod.Get).ShouldBeTrue();
        ResilienciaSharePoint.DebeReintentar(red, HttpMethod.Post).ShouldBeFalse();
    }
}
