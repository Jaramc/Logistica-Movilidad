using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LogisticaBackend.Auth;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.E2E;
using LogisticaBackend.SharePoint;
using LogisticaBackend.Tests.Integracion.Infraestructura;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Shouldly;

namespace LogisticaBackend.Tests.Integracion;

/// <summary>
/// Entorno E2E (bloque 1 de PROMPT_E2E): el controlador de soporte solo existe con
/// ASPNETCORE_ENVIRONMENT=E2E y con el secreto; en Production la ruta da 404 y la app no arranca si
/// lo encuentra activo. Además: reiniciar y sembrar, el conductor sobre el falso de SharePoint, el
/// falso de Azure con los fixtures y el reloj.
/// </summary>
[Collection(ColeccionIntegracion.Nombre)]
public class EntornoE2ETests(PostgresFixture postgres)
{
    private const string RutaReloj = "/api/_e2e/reloj";

    // ---------- Seguridad del controlador ----------

    [Fact]
    public async Task Production_LaRutaDeSoporteNoExiste_Da404AunConElSecreto()
    {
        await using var fabrica = FabricaEntorno.Production(postgres);
        using var cliente = fabrica.ClienteE2E(FabricaEntorno.SecretoE2E);

        (await cliente.GetAsync("/health/live")).StatusCode.ShouldBe(HttpStatusCode.OK); // la app sí arrancó
        // Sin sesión, igual que cualquier ruta inexistente (la FallbackPolicy responde 401 antes de buscar la ruta).
        (await cliente.GetAsync(RutaReloj)).StatusCode.ShouldBe((await cliente.GetAsync("/api/no-existe")).StatusCode);

        // Con sesión de Administrador: 404, la ruta no existe.
        var (admin, _) = await Sembrador.SesionAsync(fabrica, Roles.Administrador);
        using (admin)
        {
            admin.Http.DefaultRequestHeaders.Add(EntornoE2E.EncabezadoSecreto, FabricaEntorno.SecretoE2E);
            (await admin.GetAsync(RutaReloj)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await admin.PostAsync("/api/_e2e/reiniciar", new { semilla = "minima" })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        ControladoresDescubiertos(fabrica).ShouldNotContain(typeof(SoporteE2EController));
    }

    [Fact]
    public async Task OtroEntorno_ElControladorNoSeDescubre()
    {
        var fabrica = Fabricas.Principal(postgres); // entorno "Pruebas"; compartida: no se libera aquí
        var (cliente, _) = await Sembrador.SesionAsync(fabrica, Roles.Administrador);
        using var _c = cliente;
        cliente.Http.DefaultRequestHeaders.Add(EntornoE2E.EncabezadoSecreto, FabricaEntorno.SecretoE2E);

        (await cliente.GetAsync(RutaReloj)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        ControladoresDescubiertos(fabrica).ShouldNotContain(typeof(SoporteE2EController));
    }

    [Fact]
    public async Task E2E_SinSecretoOConOtro_Da404YConElSecretoResponde()
    {
        await using var fabrica = FabricaEntorno.E2E(postgres);

        using (var sin = fabrica.ClienteE2E())
        {
            (await sin.GetAsync(RutaReloj)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await sin.PostAsync("/api/_e2e/reiniciar", JsonContent.Create(new { }))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
        using (var otro = fabrica.ClienteE2E(FabricaEntorno.SecretoE2E[..^1] + "x"))
        {
            (await otro.GetAsync(RutaReloj)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
        using var bueno = fabrica.ClienteE2E(FabricaEntorno.SecretoE2E);
        (await bueno.GetAsync(RutaReloj)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task E2E_ElControladorNoApareceEnElOpenApi()
    {
        await using var fabrica = FabricaEntorno.E2E(postgres);
        var descripciones = fabrica.Services.GetRequiredService<Microsoft.AspNetCore.Mvc.ApiExplorer.IApiDescriptionGroupCollectionProvider>();
        descripciones.ApiDescriptionGroups.Items.SelectMany(g => g.Items)
            .ShouldNotContain(d => d.RelativePath != null && d.RelativePath.StartsWith("api/_e2e", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Development")]
    [InlineData("e2e")] // no es exactamente "E2E"
    public void Arranque_ConElControladorActivoFueraDeE2E_NoArranca(string entorno)
    {
        // Todos los controladores del ensamblado, sin el filtro por entorno: lo que pasaría si alguien lo quitara.
        var partes = new ApplicationPartManager();
        partes.ApplicationParts.Add(new AssemblyPart(typeof(Program).Assembly));
        partes.FeatureProviders.Add(new ControllerFeatureProvider());

        var ex = Should.Throw<InvalidOperationException>(() =>
            EntornoE2E.VerificarArranque(partes, new EntornoFalso(entorno), new ConfigurationBuilder().Build()));
        ex.Message.ShouldContain("controlador de soporte E2E");
    }

    [Theory]
    [InlineData("Host=127.0.0.1;Database=logistica_db;Username=u;Password=p", "_e2e")]
    [InlineData("Host=db.ejemplo.com;Database=logistica_e2e;Username=u;Password=p", "localhost")]
    public void Arranque_E2E_ConUnaBaseQueNoEsLocalNiE2E_NoArranca(string cadena, string mensaje)
    {
        _ = FabricaEntorno.SecretoE2E; // asegura la variable de entorno
        var partes = new ApplicationPartManager();
        partes.ApplicationParts.Add(new AssemblyPart(typeof(Program).Assembly));
        partes.FeatureProviders.Add(new ControllerFeatureProvider());
        var configuracion = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = cadena,
            ["Almacen:Ruta"] = "/tmp/almacen-e2e",
        }).Build();

        Should.Throw<InvalidOperationException>(() => EntornoE2E.VerificarArranque(partes, new EntornoFalso(EntornoE2E.Nombre), configuracion))
            .Message.ShouldContain(mensaje);
    }

    // ---------- Lo que ofrece ----------

    [Fact]
    public async Task Reiniciar_DejaLaSemillaMinimaYPublicaLasPlacas()
    {
        await using var fabrica = FabricaEntorno.E2E(postgres);
        using var cliente = fabrica.ClienteE2E(FabricaEntorno.SecretoE2E);

        // Algo previo que el reinicio debe borrar.
        (await cliente.PostAsync("/api/_e2e/reloj", JsonContent.Create(new { avanzar = "2.00:00:00" }))).EnsureSuccessStatusCode();
        var semilla = await ReiniciarAsync(cliente);

        semilla.GetProperty("usuarios").EnumerateArray().Select(u => u.GetProperty("rol").GetString())
            .ShouldBe([Roles.Administrador, Roles.Administrador, Roles.Administrador, Roles.Administrador,
                Roles.Revisor, Roles.Revisor, Roles.Revisor, Roles.Consulta, Roles.Consulta]);
        semilla.GetProperty("conductores").GetArrayLength().ShouldBe(3);
        semilla.GetProperty("conductores").EnumerateArray().ShouldAllBe(c => c.GetProperty("cuentaMicrosoft").GetString()!.EndsWith("@e2e.test"));
        semilla.GetProperty("vehiculos").GetArrayLength().ShouldBe(3);
        semilla.GetProperty("usuarios").EnumerateArray().ShouldAllBe(u => u.GetProperty("codigosRecuperacion").GetArrayLength() == 10);
        (await cliente.GetFromJsonAsync<JsonElement>(RutaReloj)).GetProperty("desfase").GetString().ShouldBe("00:00:00");

        // Las 3 de la semilla, publicadas en el sitio, además de las que siembra la migración de catálogos.
        var placas = await cliente.GetFromJsonAsync<Dictionary<string, int>>("/api/_e2e/sitio/placas");
        new[] { "EEA101", "EEA102", "EEA103" }.ShouldBeSubsetOf(placas!.Keys);

        // Un segundo reinicio vuelve a empezar: mismos correos, otras claves.
        var otra = await ReiniciarAsync(cliente);
        otra.GetProperty("usuarios")[0].GetProperty("email").GetString().ShouldBe(semilla.GetProperty("usuarios")[0].GetProperty("email").GetString());
        otra.GetProperty("usuarios")[0].GetProperty("claveTotp").GetString().ShouldNotBe(semilla.GetProperty("usuarios")[0].GetProperty("claveTotp").GetString());
        (await Db(fabrica, db => db.Users.CountAsync())).ShouldBe(9);
    }

    [Fact]
    public async Task UsuarioSembrado_IniciaSesionConContrasenaYTotp()
    {
        await using var fabrica = FabricaEntorno.E2E(postgres);
        using var e2e = fabrica.ClienteE2E(FabricaEntorno.SecretoE2E);
        var admin = (await ReiniciarAsync(e2e)).GetProperty("usuarios")[0];

        using var cliente = new ClienteApi(fabrica);
        await cliente.IniciarSesionAsync(admin.GetProperty("email").GetString()!, admin.GetProperty("password").GetString()!,
            admin.GetProperty("claveTotp").GetString());
        (await cliente.GetAsync("/api/conductores")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Conductor_SubeFacturaConQrYPeaje_LaLecturaSaleDeLosFixtures()
    {
        await using var fabrica = FabricaEntorno.E2E(postgres);
        using var e2e = fabrica.ClienteE2E(FabricaEntorno.SecretoE2E);
        var semilla = await ReiniciarAsync(e2e);
        var conductor = semilla.GetProperty("conductores")[0];
        var oid = conductor.GetProperty("entraObjectId").GetGuid();
        var placas = await e2e.GetFromJsonAsync<Dictionary<string, int>>("/api/_e2e/sitio/placas");

        await CrearAsync(e2e, "Perfiles", oid, new Dictionary<string, object?>());
        var viajeItem = await CrearAsync(e2e, "Viajes", oid, new Dictionary<string, object?>
        {
            [CamposSp.PlacaLookupId] = placas!["EEA101"], [CamposSp.Origen] = "BUENAVENTURA", [CamposSp.Destino] = "MEDELLIN",
            [CamposSp.Cliente] = "CLIENTE E2E", [CamposSp.Manifiesto] = "MAN-E2E-01", [CamposSp.Flete] = 3_000_000,
            [CamposSp.AnticipoDeclarado] = 1_000_000, [CamposSp.FechaInicio] = "2026-11-01T05:00:00Z", [CamposSp.EstadoApp] = CamposSp.EstadoAppAbierto,
        });
        var factura = await SoporteAsync(e2e, oid, viajeItem, "FacturaElectronica", 120_000m, "ACPM", "factura_qr_01.jpg");
        var peaje = await SoporteAsync(e2e, oid, viajeItem, "TiquetePeaje", 18_700m, "PEAJES", "peaje_01.jpg");
        var ciclo = await e2e.PostAsync("/api/_e2e/sincronizar", null);
        ciclo.EnsureSuccessStatusCode();
        var resumen = await ciclo.Content.ReadAsStringAsync() + await e2e.GetStringAsync($"/api/_e2e/sitio/Viajes/{viajeItem}")
            + await e2e.GetStringAsync($"/api/_e2e/sitio/Soportes/{factura}");

        var soportes = await Db(fabrica, db => db.Soportes.AsNoTracking().Where(s => s.SpItemId == factura || s.SpItemId == peaje)
            .OrderBy(s => s.SpItemId).ToListAsync());
        soportes.Count.ShouldBe(2, resumen);
        soportes[0].Estado.ShouldBe(EstadoSoporte.Leido);
        soportes[0].ValorLeido.ShouldBe(120_000m);
        soportes[0].Cufe.ShouldNotBeNullOrEmpty(); // el QR se decodificó
        soportes[1].ValorLeido.ShouldBe(18_700m); // lo leyó el falso de Azure con soporte_peaje_01.azure.json
        soportes[1].FuenteLectura.ShouldBe(FuenteLectura.Azure);

        // La factura va a nombre de la empresa y el QR coincide con lo impreso: sin A07 ni A08.
        var codigos = await Db(fabrica, db => db.AlertasViaje.AsNoTracking().Select(a => a.Codigo).ToListAsync());
        codigos.ShouldNotContain("A07");
        codigos.ShouldNotContain("A08");
    }

    [Fact]
    public async Task Planilla_ConElFixture_PasaPorElOcrRealYUnArchivoDesconocidoNoDa500()
    {
        await using var fabrica = FabricaEntorno.E2E(postgres);
        using var e2e = fabrica.ClienteE2E(FabricaEntorno.SecretoE2E);
        var admin = (await ReiniciarAsync(e2e)).GetProperty("usuarios")[0];
        using var cliente = new ClienteApi(fabrica);
        await cliente.IniciarSesionAsync(admin.GetProperty("email").GetString()!, admin.GetProperty("password").GetString()!,
            admin.GetProperty("claveTotp").GetString());

        var planilla = await e2e.GetByteArrayAsync("/api/_e2e/archivos/planilla_01.jpg");
        var r = await SubirPlanillaAsync(cliente, planilla);
        r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
        var datos = (await r.JsonAsync()).GetProperty("data");
        datos.GetProperty("placa").GetString().ShouldBe("FIW925"); // lo mismo que PlanillaReal01Tests
        datos.GetProperty("detalleGastos").GetArrayLength().ShouldBe(17);

        var desconocido = await e2e.GetByteArrayAsync("/api/_e2e/archivos/desconocido_01.jpg");
        var r2 = await SubirPlanillaAsync(cliente, desconocido);
        ((int)r2.StatusCode).ShouldBeInRange(400, 502);
        ((int)r2.StatusCode).ShouldNotBe(500);
    }

    [Fact]
    public async Task Reloj_AvanzaParaTodaLaApp()
    {
        await using var fabrica = FabricaEntorno.E2E(postgres);
        using var e2e = fabrica.ClienteE2E(FabricaEntorno.SecretoE2E);
        var antes = DateTimeOffset.UtcNow;

        var r = await e2e.PostAsync("/api/_e2e/reloj", JsonContent.Create(new { avanzar = "31.00:00:00" }));
        r.StatusCode.ShouldBe(HttpStatusCode.OK);
        var ahora = (await r.JsonAsync()).GetProperty("ahora").GetDateTimeOffset();
        (ahora - antes).ShouldBeGreaterThanOrEqualTo(TimeSpan.FromDays(31));
        fabrica.Services.GetRequiredService<TimeProvider>().GetUtcNow().ShouldBeGreaterThan(antes.AddDays(30));

        (await e2e.PostAsync("/api/_e2e/reloj", JsonContent.Create(new { desfase = "00:00:00" }))).EnsureSuccessStatusCode();
        (fabrica.Services.GetRequiredService<TimeProvider>().GetUtcNow() - DateTimeOffset.UtcNow).Duration().ShouldBeLessThan(TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task OpenApi_DevuelveElDocumentoSinLasRutasDeSoporte()
    {
        await using var fabrica = FabricaEntorno.E2E(postgres);
        using var e2e = fabrica.ClienteE2E(FabricaEntorno.SecretoE2E);

        var documento = await e2e.GetFromJsonAsync<JsonElement>("/api/_e2e/openapi");
        var rutas = documento.GetProperty("paths").EnumerateObject().Select(p => p.Name).ToList();
        rutas.Count.ShouldBeGreaterThan(40);
        rutas.ShouldContain("/api/viajes/{id}/aprobar");
        rutas.ShouldNotContain(r => r.StartsWith("/api/_e2e", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sitio_ElementoInexistenteOBase64Invalido_Da4xxNunca500()
    {
        await using var fabrica = FabricaEntorno.E2E(postgres);
        using var e2e = fabrica.ClienteE2E(FabricaEntorno.SecretoE2E);

        (await e2e.GetAsync("/api/_e2e/sitio/Viajes/999")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var id = await CrearAsync(e2e, "Soportes", Guid.NewGuid(), new Dictionary<string, object?> { [CamposSp.Tipo] = "ReciboInformal" });
        (await e2e.PostAsync($"/api/_e2e/sitio/Soportes/{id}/adjuntos", JsonContent.Create(new { nombre = "x.jpg", base64 = "no es base64!" })))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    // ---------- Ayudas ----------

    private static async Task<JsonElement> ReiniciarAsync(HttpClient e2e)
    {
        var r = await e2e.PostAsync("/api/_e2e/reiniciar", JsonContent.Create(new { semilla = "minima" }));
        r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
        return await r.JsonAsync();
    }

    /// <summary>Los campos van en un diccionario: los nombres de SharePoint distinguen mayúsculas (sin camelCase).</summary>
    private static async Task<int> CrearAsync(HttpClient e2e, string lista, Guid autor, Dictionary<string, object?> campos)
    {
        var r = await e2e.PostAsync($"/api/_e2e/sitio/{lista}", JsonContent.Create(new { autor, campos }));
        r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
        return (await r.JsonAsync()).GetProperty("id").GetInt32();
    }

    private static async Task<int> SoporteAsync(HttpClient e2e, Guid oid, int viajeItem, string tipo, decimal valor, string categoria, string archivo)
    {
        var id = await CrearAsync(e2e, "Soportes", oid, new Dictionary<string, object?>
        {
            [CamposSp.ViajeLookupId] = viajeItem, [CamposSp.Tipo] = tipo, [CamposSp.ValorConductor] = valor, [CamposSp.Categoria] = categoria,
            [CamposSp.CapturadoEn] = "2026-11-02T13:45:10Z",
        });
        (await e2e.PostAsync($"/api/_e2e/sitio/Soportes/{id}/adjuntos", JsonContent.Create(new { nombre = archivo, archivo })))
            .EnsureSuccessStatusCode();
        // Segundo guardado de la app: ya subieron las fotos.
        (await e2e.PatchAsync($"/api/_e2e/sitio/Soportes/{id}", JsonContent.Create(new { autor = oid, campos = new Dictionary<string, object?> { [CamposSp.Listo] = true } })))
            .EnsureSuccessStatusCode();
        return id;
    }

    private static async Task<HttpResponseMessage> SubirPlanillaAsync(ClienteApi cliente, byte[] archivo)
    {
        if (cliente.TokenCsrf is null) await cliente.PedirTokenCsrfAsync();
        var contenido = new MultipartFormDataContent();
        var parte = new ByteArrayContent(archivo);
        parte.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
        contenido.Add(parte, "file", "planilla.jpg");
        var mensaje = new HttpRequestMessage(HttpMethod.Post, "/api/planillas/extraer") { Content = contenido };
        mensaje.Headers.Add(ConfiguracionAntiforgery.NombreEncabezado, cliente.TokenCsrf);
        return await cliente.Http.SendAsync(mensaje);
    }

    private static async Task<T> Db<T>(FabricaEntorno fabrica, Func<AppDbContext, Task<T>> consulta)
    {
        using var scope = fabrica.Services.CreateScope();
        return await consulta(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private static IReadOnlyList<Type> ControladoresDescubiertos(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> fabrica)
    {
        var feature = new ControllerFeature();
        fabrica.Services.GetRequiredService<ApplicationPartManager>().PopulateFeature(feature);
        return feature.Controllers.Select(c => c.AsType()).ToList();
    }

    private sealed class EntornoFalso(string nombre) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = nombre;
        public string ApplicationName { get; set; } = "LogisticaBackend";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
