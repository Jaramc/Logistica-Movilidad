using System.Net;
using LogisticaBackend.SharePoint;
using Microsoft.Graph;
using Shouldly;

namespace LogisticaBackend.Tests.SharePoint;

/// <summary>
/// Bloque 4 de la fase 2: la implementación real (Graph + REST) contra un HttpMessageHandler
/// falso. Comprueba las URL, el mapeo y los errores sin salir a la red.
/// </summary>
public class SitioViajesGraphTests
{
    private const string Sitio = "contoso.sharepoint.com,11111111-1111-1111-1111-111111111111,22222222-2222-2222-2222-222222222222";
    private const string ListaViajes = "33333333-3333-3333-3333-333333333333";
    private const string ListaPlacas = "44444444-4444-4444-4444-444444444444";
    private static readonly Guid Conductor1 = Guid.Parse("55555555-5555-5555-5555-555555555555");

    private static readonly SharePointOptions Opciones = new()
    {
        Habilitado = true,
        SitioId = Sitio,
        SitioUrl = "https://contoso.sharepoint.com/sites/Viajes",
        Listas = new ListasSharePoint
        {
            Placas = ListaPlacas, Viajes = ListaViajes, Soportes = Guid.NewGuid().ToString(),
            Perfiles = Guid.NewGuid().ToString(), Reportes = Guid.NewGuid().ToString(),
        },
    };

    private static SitioViajesGraph Sitio_(ManejadorHttpFalso graph, ManejadorHttpFalso? rest = null)
    {
        var cliente = new GraphServiceClient(new HttpClient(graph), new CredencialFalsa(), ["https://graph.microsoft.com/.default"]);
        var http = new HttpClient(rest ?? new ManejadorHttpFalso(() => ManejadorHttpFalso.Json("{}")))
        {
            BaseAddress = new Uri("https://contoso.sharepoint.com/sites/Viajes/"),
        };
        return new SitioViajesGraph(cliente, http, Opciones);
    }

    [Fact]
    public async Task LeerCambios_PrimeraPagina_PideDeltaConCamposYMapea()
    {
        var siguiente = $"https://graph.microsoft.com/v1.0/sites/{Sitio}/lists/{ListaViajes}/items/delta?token=pagina2";
        var graph = new ManejadorHttpFalso(() => ManejadorHttpFalso.Json($$"""
            {
              "@odata.nextLink": "{{siguiente}}",
              "value": [
                {
                  "id": "1",
                  "createdDateTime": "2026-11-20T15:00:00Z",
                  "createdBy": { "user": { "id": "{{Conductor1}}", "displayName": "Conductor uno" } },
                  "fields": { "@odata.etag": "\"x,1\"", "PlacaLookupId": "3", "Flete": 1500000.0, "FechaInicio": "2026-11-01T05:00:00Z", "EstadoApp": "Abierto" }
                },
                { "id": "2", "deleted": { "state": "deleted" } }
              ]
            }
            """));

        var pagina = await Sitio_(graph).LeerCambiosAsync(ListaSitio.Viajes, null);

        var uri = graph.Peticiones.ShouldHaveSingleItem().Uri;
        Uri.UnescapeDataString(uri.AbsolutePath).ShouldStartWith($"/v1.0/sites/{Sitio}/lists/{ListaViajes}/items/delta", customMessage: uri.ToString());
        Uri.UnescapeDataString(uri.Query).ShouldContain("$expand=fields");
        graph.Peticiones[0].Autorizacion.ShouldBe("Bearer token-falso");

        pagina.SiguientePagina.ShouldBe(siguiente);
        pagina.DeltaLink.ShouldBeNull();
        pagina.Elementos.Count.ShouldBe(2);

        var viaje = MapeoSharePoint.AViaje(pagina.Elementos[0]);
        viaje.CreadoPor.ShouldBe(Conductor1);
        viaje.PlacaId.ShouldBe(3);
        viaje.Flete.ShouldBe(1_500_000m);
        viaje.FechaInicio.ShouldBe(new DateOnly(2026, 11, 1));
        pagina.Elementos[0].Campos.ShouldNotContainKey("@odata.etag");
        pagina.Elementos[1].Eliminado.ShouldBeTrue();
    }

    [Fact]
    public async Task LeerCambios_ConEnlace_LoSigueTalCualYDevuelveDeltaLink()
    {
        var enlace = $"https://graph.microsoft.com/v1.0/sites/{Sitio}/lists/{ListaViajes}/items/delta?token=pagina2";
        var delta = $"https://graph.microsoft.com/v1.0/sites/{Sitio}/lists/{ListaViajes}/items/delta?token=fin";
        var graph = new ManejadorHttpFalso(() => ManejadorHttpFalso.Json($$"""{ "@odata.deltaLink": "{{delta}}", "value": [] }"""));

        var pagina = await Sitio_(graph).LeerCambiosAsync(ListaSitio.Viajes, enlace);

        graph.Peticiones.ShouldHaveSingleItem().Uri.ToString().ShouldBe(enlace);
        pagina.DeltaLink.ShouldBe(delta);
        pagina.SiguientePagina.ShouldBeNull();
        pagina.Elementos.ShouldBeEmpty();
    }

    [Fact]
    public async Task LeerCambios_EnlaceQueNoEsDeGraph_SeRechazaSinLlamar()
    {
        var graph = new ManejadorHttpFalso(() => ManejadorHttpFalso.Json("{}"));
        await Should.ThrowAsync<SitioViajesException>(() =>
            Sitio_(graph).LeerCambiosAsync(ListaSitio.Viajes, "https://atacante.example/v1.0/delta?token=x"));
        graph.Peticiones.ShouldBeEmpty();
    }

    [Fact]
    public async Task LeerCambios_429_SeTraduceASitioViajesExceptionDeLimite()
    {
        var graph = new ManejadorHttpFalso(() => ManejadorHttpFalso.Codigo(HttpStatusCode.TooManyRequests));
        var ex = await Should.ThrowAsync<SitioViajesException>(() => Sitio_(graph).LeerCambiosAsync(ListaSitio.Viajes, null));
        ex.CodigoHttp.ShouldBe(429);
        ex.EsLimite.ShouldBeTrue();
    }

    [Fact]
    public async Task LeerElemento_404_DevuelveNull()
    {
        var graph = new ManejadorHttpFalso(() => ManejadorHttpFalso.Codigo(HttpStatusCode.NotFound));
        (await Sitio_(graph).LeerElementoAsync(ListaSitio.Viajes, 99)).ShouldBeNull();
        graph.Peticiones[0].Uri.AbsolutePath.ShouldEndWith($"/lists/{ListaViajes}/items/99");
    }

    [Fact]
    public async Task ActualizarCampos_HacePatchSoloDeLosCamposIndicados()
    {
        var graph = new ManejadorHttpFalso(() => ManejadorHttpFalso.Json("{}"));
        await Sitio_(graph).ActualizarCamposAsync(ListaSitio.Viajes, 7, new Dictionary<string, object?>
        {
            [CamposSp.IdSistema] = 42,
            [CamposSp.MensajeSistema] = "Tu cuenta no está vinculada. Avisa a la administración.",
            [CamposSp.SaldoEstimado] = 5_700m,
        });

        var p = graph.Peticiones.ShouldHaveSingleItem();
        p.Metodo.ShouldBe(HttpMethod.Patch);
        p.Uri.AbsolutePath.ShouldEndWith($"/lists/{ListaViajes}/items/7/fields");
        p.Cuerpo.ShouldNotBeNull();
        p.Cuerpo.ShouldContain("\"IdSistema\":42");
        p.Cuerpo.ShouldContain("\"SaldoEstimado\":5700");
        p.Cuerpo.ShouldContain("Tu cuenta no est");
        p.Cuerpo.ShouldNotContain("EstadoApp");
    }

    [Fact]
    public async Task ListarYCrearPlacas_RecorrePaginasYCrea()
    {
        var siguiente = $"https://graph.microsoft.com/v1.0/sites/{Sitio}/lists/{ListaPlacas}/items?$skiptoken=2";
        var graph = new ManejadorHttpFalso(
            () => ManejadorHttpFalso.Json($$"""{ "@odata.nextLink": "{{siguiente}}", "value": [ { "id": "1", "fields": { "Title": "FKP217" } } ] }"""),
            () => ManejadorHttpFalso.Json("""{ "value": [ { "id": "2", "fields": { "Title": "FKP364" } } ] }"""),
            () => ManejadorHttpFalso.Json("""{ "id": "3", "fields": { "Title": "GGG831" } }""", HttpStatusCode.Created));
        var sitio = Sitio_(graph);

        var placas = await sitio.ListarPlacasAsync();
        placas.ShouldBe(new Dictionary<string, int> { ["FKP217"] = 1, ["FKP364"] = 2 }, ignoreOrder: true);

        (await sitio.CrearPlacaAsync("GGG831")).ShouldBe(3);
        graph.Peticiones[2].Metodo.ShouldBe(HttpMethod.Post);
        graph.Peticiones[2].Cuerpo!.ShouldContain("\"Title\":\"GGG831\"");
    }

    [Fact]
    public async Task Adjuntos_UsanLaRestDeSharePointConElGuidDeLaLista()
    {
        var rest = new ManejadorHttpFalso(
            () => ManejadorHttpFalso.Json("""{ "value": [ { "FileName": "planilla.jpg" }, { "FileName": "foto de O'Brien.png" } ] }"""),
            () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0x01]) });
        var sitio = Sitio_(new ManejadorHttpFalso(() => ManejadorHttpFalso.Json("{}")), rest);

        var adjuntos = await sitio.ListarAdjuntosAsync(ListaSitio.Viajes, 7);
        adjuntos.Select(a => a.Nombre).ShouldBe(["planilla.jpg", "foto de O'Brien.png"]);
        rest.Peticiones[0].Uri.ToString().ShouldBe(
            $"https://contoso.sharepoint.com/sites/Viajes/_api/web/lists(guid'{ListaViajes}')/items(7)/AttachmentFiles");

        await using var contenido = await sitio.DescargarAdjuntoAsync(ListaSitio.Viajes, 7, "foto de O'Brien.png");
        using var copia = new MemoryStream();
        await contenido.CopyToAsync(copia);
        copia.ToArray().ShouldBe(new byte[] { 0xFF, 0xD8, 0xFF, 0x01 });
        // Comilla simple duplicada (OData) y luego codificada en la URL (%27%27).
        rest.Peticiones[1].Uri.AbsoluteUri.ShouldEndWith("/AttachmentFiles('foto%20de%20O%27%27Brien.png')/$value");
        Uri.UnescapeDataString(rest.Peticiones[1].Uri.AbsoluteUri).ShouldEndWith("/AttachmentFiles('foto de O''Brien.png')/$value");
    }

    [Fact]
    public async Task ListarVersiones_PideElHistorialYMapeaQuienLasHizo()
    {
        var siguiente = $"https://graph.microsoft.com/v1.0/sites/{Sitio}/lists/{ListaViajes}/items/7/versions?$skiptoken=2";
        var graph = new ManejadorHttpFalso(
            () => ManejadorHttpFalso.Json($$"""
                {
                  "@odata.nextLink": "{{siguiente}}",
                  "value": [
                    { "id": "3.0", "lastModifiedDateTime": "2026-11-20T16:00:00Z", "lastModifiedBy": { "application": { "id": "x", "displayName": "Logistica Backend" } } },
                    { "id": "2.0", "lastModifiedDateTime": "2026-11-20T15:30:00Z", "lastModifiedBy": { "user": { "id": "{{Conductor1}}" } } }
                  ]
                }
                """),
            () => ManejadorHttpFalso.Json($$"""{ "value": [ { "id": "1.0", "lastModifiedDateTime": "2026-11-20T15:00:00Z", "lastModifiedBy": { "user": { "id": "{{Conductor1}}" } } } ] }"""));

        var versiones = await Sitio_(graph).ListarVersionesAsync(ListaSitio.Viajes, 7);

        Uri.UnescapeDataString(graph.Peticiones[0].Uri.AbsolutePath).ShouldEndWith($"/lists/{ListaViajes}/items/7/versions");
        graph.Peticiones[1].Uri.ToString().ShouldBe(siguiente);
        versiones.Select(v => v.Id).ShouldBe(["3.0", "2.0", "1.0"]);
        versiones[0].ModificadoPor.ShouldBeNull(); // la aplicación
        versiones[1].ModificadoPor.ShouldBe(Conductor1);
        versiones[1].ModificadoEn.ShouldBe(new DateTimeOffset(2026, 11, 20, 15, 30, 0, TimeSpan.Zero));
    }

    [Fact]
    public async Task Adjuntos_ErrorDeLaRest_SeTraduce()
    {
        var rest = new ManejadorHttpFalso(() => ManejadorHttpFalso.Codigo(HttpStatusCode.Forbidden));
        var sitio = Sitio_(new ManejadorHttpFalso(() => ManejadorHttpFalso.Json("{}")), rest);
        (await Should.ThrowAsync<SitioViajesException>(() => sitio.ListarAdjuntosAsync(ListaSitio.Viajes, 7))).CodigoHttp.ShouldBe(403);
    }

    [Fact]
    public async Task TokenSharePoint_PideElAlcanceDelTenantYNoSaleDelSitio()
    {
        var credencial = new CredencialFalsa();
        var final = new ManejadorHttpFalso(() => ManejadorHttpFalso.Json("{}"));
        var http = new HttpClient(new TokenSharePointHandler(credencial, "https://contoso.sharepoint.com") { InnerHandler = final });

        await http.GetAsync("https://contoso.sharepoint.com/sites/Viajes/_api/web");
        final.Peticiones[0].Autorizacion.ShouldBe("Bearer token-falso");
        credencial.AlcancesPedidos.ShouldHaveSingleItem().ShouldBe(["https://contoso.sharepoint.com/.default"]);

        await Should.ThrowAsync<InvalidOperationException>(() => http.GetAsync("https://otro.example/_api/web"));
        final.Peticiones.Count.ShouldBe(1);
    }
}
