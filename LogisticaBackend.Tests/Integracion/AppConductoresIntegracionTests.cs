using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using LogisticaBackend.Auth;
using LogisticaBackend.Controllers;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Services;
using LogisticaBackend.Services.LecturaSoportes;
using LogisticaBackend.Tests.Integracion.Infraestructura;
using LogisticaBackend.Tests.LecturaSoportes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace LogisticaBackend.Tests.Integracion;

/// <summary>
/// App web de los conductores: el acceso lo crea la oficina, la sesión del conductor no abre nada del panel (ni al
/// revés), el conductor solo ve lo suyo (404 para lo de otro) y lo que envía entra por el mismo camino que la app.
/// Todos los datos son inventados.
/// </summary>
[Collection(ColeccionIntegracion.Nombre)]
public class AppConductoresIntegracionTests
{
    private const string ClaveBuena = "Tractor de Juana 7";

    private readonly FabricaApi _fabrica;

    public AppConductoresIntegracionTests(PostgresFixture postgres)
    {
        _fabrica = Fabricas.Conductores(postgres);
        _fabrica.AzureSoportes.Disponible = true;
        _fabrica.AzureSoportes.FallarSiempre = null;
    }

    private Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> consulta) =>
        Sembrador.EnScopeAsync(_fabrica, sp => consulta(sp.GetRequiredService<AppDbContext>()));

    private static string PlacaNueva() =>
        $"{string.Concat(Enumerable.Range(0, 3).Select(_ => (char)('A' + Random.Shared.Next(26))))}{Random.Shared.Next(0, 1000):000}";

    private sealed record ConductorPrueba(int Id, string Cedula, string Placa, string Nombre);

    private async Task<ConductorPrueba> CrearConductorAsync()
    {
        var placa = PlacaNueva();
        var cedula = Random.Shared.Next(100_000_000, 999_999_999).ToString();
        var nombre = "CONDUCTOR APP PRUEBA";
        var id = await DbAsync(async db =>
        {
            var c = new Conductor { Codigo = $"W{Random.Shared.Next(1_000_000, 9_999_999)}", NombreCompleto = nombre, Cedula = cedula };
            db.Conductores.Add(c);
            db.Vehiculos.Add(new Vehiculo { Placa = placa });
            await db.SaveChangesAsync();
            return c.Id;
        });
        return new ConductorPrueba(id, cedula, placa, nombre);
    }

    private async Task<ClienteApi> AdminAsync() => (await Sembrador.SesionAsync(_fabrica, Roles.Administrador)).Cliente;

    private static async Task<string> CrearAccesoAsync(ClienteApi admin, int conductorId)
    {
        var r = await admin.PostAsync($"/api/conductores/{conductorId}/acceso");
        r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
        r.Headers.CacheControl!.NoStore.ShouldBeTrue();
        return (await r.JsonAsync()).GetProperty("codigo").GetString()!;
    }

    private static Task<HttpResponseMessage> IngresarAsync(ClienteApi cliente, string cedula, string clave) =>
        cliente.PostAsync("/api/conductor/auth/ingresar", new { cedula, clave });

    /// <summary>Conductor con acceso, clave propia y la autorización de datos aceptada.</summary>
    private async Task<(ClienteApi Cliente, ConductorPrueba Conductor)> ConductorListoAsync(ClienteApi? admin = null)
    {
        var conductor = await CrearConductorAsync();
        admin ??= await AdminAsync();
        var codigo = await CrearAccesoAsync(admin, conductor.Id);
        var cliente = new ClienteApi(_fabrica);
        (await IngresarAsync(cliente, conductor.Cedula, codigo)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var cambio = await cliente.PostAsync("/api/conductor/auth/cambiar-clave", new { claveNueva = ClaveBuena });
        cambio.StatusCode.ShouldBe(HttpStatusCode.OK, await cambio.Content.ReadAsStringAsync());
        var acepto = await cliente.PostAsync("/api/conductor/auth/consentimiento", new { version = ConsentimientoConductor.Version });
        acepto.StatusCode.ShouldBe(HttpStatusCode.OK, await acepto.Content.ReadAsStringAsync());
        return (cliente, conductor);
    }

    private static async Task<int> AbrirViajeAsync(ClienteApi cliente, string placa)
    {
        var r = await cliente.PostAsync("/api/conductor/viajes", new
        {
            placa, origen = "MEDELLIN", destino = "BOGOTA", cliente = "CLIENTE INVENTADO", flete = 2_500_000m, anticipo = 500_000m,
        });
        r.StatusCode.ShouldBe(HttpStatusCode.Created, await r.Content.ReadAsStringAsync());
        return (await r.JsonAsync()).GetProperty("id").GetInt32();
    }

    private static async Task<HttpResponseMessage> GastoAsync(ClienteApi cliente, int viajeId, byte[]? foto = null, string? clave = null,
        string tipo = "TiquetePeaje", string tipoContenido = "image/jpeg", decimal valor = 18_700m)
    {
        if (cliente.TokenCsrf is null) await cliente.PedirTokenCsrfAsync();
        var contenido = new ByteArrayContent(foto ?? ImagenesQr.FotoDeSemilla("gasto-" + Guid.NewGuid()));
        contenido.Headers.ContentType = new MediaTypeHeaderValue(tipoContenido);
        var form = new MultipartFormDataContent
        {
            { new StringContent(tipo), "tipo" },
            { new StringContent("Peajes"), "categoria" },
            { new StringContent(valor.ToString(System.Globalization.CultureInfo.InvariantCulture)), "valor" },
            { new StringContent("PEAJE INVENTADO"), "nombreVendedor" },
            { new StringContent("Peaje de la vía"), "nota" },
            { contenido, "fotos", "foto.jpg" },
        };
        var mensaje = new HttpRequestMessage(HttpMethod.Post, $"/api/conductor/viajes/{viajeId}/soportes") { Content = form };
        mensaje.Headers.Add(ConfiguracionAntiforgery.NombreEncabezado, cliente.TokenCsrf);
        mensaje.Headers.Add("Idempotency-Key", clave ?? Guid.NewGuid().ToString());
        return await cliente.Http.SendAsync(mensaje);
    }

    private static string Detalle(JsonElement problema) => problema.GetProperty("detail").GetString()!;

    // ------------------------------------------------------------------ acceso y primer ingreso

    [Fact]
    public async Task PrimerIngreso_CodigoDeUnSoloUso_CambioDeClave_YConsentimiento()
    {
        var conductor = await CrearConductorAsync();
        using var admin = await AdminAsync();
        var codigo = await CrearAccesoAsync(admin, conductor.Id);
        codigo.Length.ShouldBe(8);
        codigo.ShouldAllBe(c => CodigoTemporalConductor.Alfabeto.Contains(c));

        using var cliente = new ClienteApi(_fabrica);
        // Escrito en minúsculas y con un guion: igual sirve.
        var r = await IngresarAsync(cliente, conductor.Cedula, codigo[..4].ToLowerInvariant() + "-" + codigo[4..]);
        r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
        var sesion = await r.JsonAsync();
        sesion.GetProperty("requiereCambioClave").GetBoolean().ShouldBeTrue();
        sesion.GetProperty("requiereConsentimiento").GetBoolean().ShouldBeTrue();

        // La sesión del código solo cambia la clave.
        (await cliente.GetAsync("/api/conductor/perfil")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await cliente.GetAsync("/api/conductor/auth/consentimiento")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await cliente.PostAsync("/api/conductor/reportes", new { tipo = "Otro", nota = "x" })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await cliente.GetAsync("/api/conductor/auth/sesion")).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Clave débil: mensajes claros.
        var debil = await cliente.PostAsync("/api/conductor/auth/cambiar-clave", new { claveNueva = conductor.Cedula + "ab" });
        debil.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var errores = (await debil.JsonAsync()).GetProperty("errors").GetProperty("claveNueva").EnumerateArray().Select(e => e.GetString()).ToList();
        errores.ShouldContain(PoliticaClaveConductor.MensajeCedula);
        errores.ShouldContain(PoliticaClaveConductor.MensajeDigitos);

        (await cliente.PostAsync("/api/conductor/auth/cambiar-clave", new { claveNueva = ClaveBuena })).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Sin la autorización de datos, la API responde 403 con su código.
        var sinConsentimiento = await cliente.GetAsync("/api/conductor/perfil");
        sinConsentimiento.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await sinConsentimiento.JsonAsync()).GetProperty("codigo").GetString().ShouldBe(ConsentimientoConductor.CodigoPendiente);

        var texto = await (await cliente.GetAsync("/api/conductor/auth/consentimiento")).JsonAsync();
        texto.GetProperty("texto").GetString()!.ShouldStartWith("PENDIENTE DE REVISIÓN POR LA EMPRESA");
        (await cliente.PostAsync("/api/conductor/auth/consentimiento", new { version = "otra" })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await cliente.PostAsync("/api/conductor/auth/consentimiento", new { version = ConsentimientoConductor.Version })).StatusCode.ShouldBe(HttpStatusCode.OK);

        var perfil = await cliente.GetAsync("/api/conductor/perfil");
        perfil.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await perfil.JsonAsync()).GetProperty("consentimientoAceptado").GetBoolean().ShouldBeTrue();

        // El código ya se usó: no vuelve a servir. La clave nueva sí.
        using var otro = new ClienteApi(_fabrica);
        var repetido = await IngresarAsync(otro, conductor.Cedula, codigo);
        repetido.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        Detalle(await repetido.JsonAsync()).ShouldBe(ConductorAuthController.MensajeIngresoFallido);
        (await IngresarAsync(otro, conductor.Cedula, ClaveBuena)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // La auditoría nunca guarda el código ni la clave.
        var detalles = await DbAsync(db => db.Auditoria.AsNoTracking().Where(a => a.EntidadId == conductor.Id.ToString() && a.Entidad == "Conductor")
            .Select(a => a.Detalle).ToListAsync());
        detalles.ShouldNotBeEmpty();
        detalles.ShouldAllBe(d => d == null || (!d.Contains(codigo) && !d.Contains(ClaveBuena)));
    }

    [Fact]
    public async Task CodigoVencido_NoSirve_YRestablecer_DaUnoNuevo()
    {
        var conductor = await CrearConductorAsync();
        using var admin = await AdminAsync();
        var codigo = await CrearAccesoAsync(admin, conductor.Id);
        await DbAsync(db => db.Users.Where(u => u.UserName == conductor.Cedula)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.PasswordTemporalExpiraEn, DateTime.UtcNow.AddMinutes(-1))));

        using var cliente = new ClienteApi(_fabrica);
        (await IngresarAsync(cliente, conductor.Cedula, codigo)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        var r = await admin.PostAsync($"/api/conductores/{conductor.Id}/acceso");
        var nuevo = await r.JsonAsync();
        nuevo.GetProperty("restablecido").GetBoolean().ShouldBeTrue();
        var codigoNuevo = nuevo.GetProperty("codigo").GetString()!;
        codigoNuevo.ShouldNotBe(codigo);
        (await IngresarAsync(cliente, conductor.Cedula, codigoNuevo)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task CincoIntentosFallidos_BloqueanQuinceMinutos_ConElMismoMensaje()
    {
        var (_, conductor) = await ConductorListoAsync();
        using var cliente = new ClienteApi(_fabrica);
        for (var i = 0; i < 5; i++)
        {
            var r = await IngresarAsync(cliente, conductor.Cedula, "clave equivocada " + i);
            r.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            Detalle(await r.JsonAsync()).ShouldBe(ConductorAuthController.MensajeIngresoFallido);
        }
        var bloqueado = await IngresarAsync(cliente, conductor.Cedula, ClaveBuena);
        bloqueado.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        Detalle(await bloqueado.JsonAsync()).ShouldBe(ConductorAuthController.MensajeIngresoFallido);

        // Una cédula sin acceso recibe exactamente lo mismo.
        var inexistente = await IngresarAsync(cliente, "123456789012", ClaveBuena);
        inexistente.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        Detalle(await inexistente.JsonAsync()).ShouldBe(ConductorAuthController.MensajeIngresoFallido);

        (await DbAsync(db => db.Auditoria.AnyAsync(a => a.Accion == AccionesAuditoria.ConductorBloqueado && a.EntidadId == conductor.Id.ToString())))
            .ShouldBeTrue();
    }

    // ------------------------------------------------------------------ aislamiento del panel

    private List<(string Metodo, string Ruta, bool Anonimo)> Endpoints()
    {
        var fuente = _fabrica.Services.GetRequiredService<EndpointDataSource>();
        return fuente.Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods ?? ["GET"])
                .Select(m => (m, "/" + (e.RoutePattern.RawText ?? "").TrimStart('/'), e.Metadata.GetMetadata<IAllowAnonymous>() is not null)))
            .ToList();
    }

    /// <summary>Por segmentos, como el middleware: /api/conductores es del panel.</summary>
    private static bool EsDelConductor(string ruta) =>
        new Microsoft.AspNetCore.Http.PathString(ruta).StartsWithSegments(SesionConductor.PrefijoRutas, StringComparison.OrdinalIgnoreCase);

    private static string RutaConcreta(string patron) =>
        System.Text.RegularExpressions.Regex.Replace(patron, @"\{(\w+)(:(\w+))?\??\}", m => m.Groups[3].Value switch
        {
            "int" => "1",
            "guid" => Guid.NewGuid().ToString(),
            _ => "x",
        });

    [Fact]
    public async Task SesionDeConductor_EnCadaEndpointDelPanel_Responde401o403()
    {
        var (cliente, _) = await ConductorListoAsync();
        using var _c = cliente;
        var fallas = new List<string>();
        var panel = Endpoints().Where(e => !e.Anonimo && !EsDelConductor(e.Ruta)).ToList();
        panel.Count.ShouldBeGreaterThan(50);
        foreach (var (metodo, ruta, _) in panel)
        {
            var r = await cliente.EnviarAsync(new HttpMethod(metodo), RutaConcreta(ruta));
            if (r.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)) fallas.Add($"{metodo} {ruta} -> {(int)r.StatusCode}");
        }
        fallas.ShouldBeEmpty();
        // Movi no está disponible para conductores.
        (await cliente.PostAsync("/api/movi/mensajes", new { mensaje = "¿cuál es mi saldo?" })).StatusCode
            .ShouldBeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task SesionDelPanel_EnCadaEndpointDelConductor_Responde401o403()
    {
        foreach (var rol in Roles.Todos)
        {
            var (cliente, _) = await Sembrador.SesionAsync(_fabrica, rol);
            using var _c = cliente;
            var fallas = new List<string>();
            foreach (var (metodo, ruta, _) in Endpoints().Where(e => !e.Anonimo && EsDelConductor(e.Ruta)))
            {
                var r = await cliente.EnviarAsync(new HttpMethod(metodo), RutaConcreta(ruta));
                if (r.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)) fallas.Add($"{rol}: {metodo} {ruta} -> {(int)r.StatusCode}");
            }
            fallas.ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task UsuarioDelPanel_NoEntraPorElLoginDelConductor_YElConductorNoEntraAlPanel()
    {
        var admin = await Sembrador.CrearUsuarioAsync(_fabrica, Roles.Administrador);
        using var cliente = new ClienteApi(_fabrica);
        (await IngresarAsync(cliente, admin.Email, admin.Password)).StatusCode.ShouldBeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.UnprocessableEntity);
        // Aunque su nombre de usuario fuera solo números, sin el rol Conductor tampoco entra.
        await DbAsync(db => db.Users.Where(u => u.Id == admin.Id).ExecuteUpdateAsync(s => s
            .SetProperty(u => u.UserName, "998877665").SetProperty(u => u.NormalizedUserName, "998877665")));
        (await IngresarAsync(cliente, "998877665", admin.Password)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        var (conductorCliente, conductor) = await ConductorListoAsync();
        using var _c = conductorCliente;
        (await cliente.PostAsync("/api/auth/login", new { email = conductor.Cedula + "@pruebas.co", password = ClaveBuena }))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        // Con la cookie del conductor, el panel no la reconoce.
        (await conductorCliente.GetAsync("/api/auth/me")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        // Y la pantalla Usuarios no lo muestra.
        using var adminCliente = await AdminAsync();
        var usuarios = await (await adminCliente.GetAsync("/api/usuarios")).JsonAsync();
        usuarios.EnumerateArray().ShouldNotContain(u => u.GetProperty("email").GetString() == null);
    }

    [Fact]
    public async Task QuitarAcceso_YDesactivarAlConductor_CierranLaSesionEnLaSiguientePeticion()
    {
        using var admin = await AdminAsync();
        var (cliente, conductor) = await ConductorListoAsync(admin);
        using var _c = cliente;
        (await cliente.GetAsync("/api/conductor/perfil")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.EnviarAsync(HttpMethod.Delete, $"/api/conductores/{conductor.Id}/acceso")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await cliente.GetAsync("/api/conductor/perfil")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await IngresarAsync(new ClienteApi(_fabrica), conductor.Cedula, ClaveBuena)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        var (cliente2, conductor2) = await ConductorListoAsync(admin);
        using var _c2 = cliente2;
        (await cliente2.GetAsync("/api/conductor/perfil")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PostAsync($"/api/conductores/{conductor2.Id}/desactivar")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await cliente2.GetAsync("/api/conductor/perfil")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await DbAsync(db => db.Auditoria.CountAsync(a => a.Accion == AccionesAuditoria.ConductorAccesoQuitado
            && (a.EntidadId == conductor.Id.ToString() || a.EntidadId == conductor2.Id.ToString())))).ShouldBe(2);
    }

    [Fact]
    public async Task EstadoDelAcceso_EnLaListaDeConductores_SoloParaElAdministrador()
    {
        using var admin = await AdminAsync();
        var conductor = await CrearConductorAsync();
        async Task<JsonElement?> AccesoAsync(ClienteApi quien)
        {
            var lista = await (await quien.GetAsync("/api/conductores")).JsonAsync();
            var fila = lista.EnumerateArray().First(c => c.GetProperty("id").GetInt32() == conductor.Id);
            var acceso = fila.GetProperty("accesoApp");
            return acceso.ValueKind == JsonValueKind.Null ? null : acceso;
        }
        string Estado(JsonElement? a) => a!.Value.GetProperty("estado").GetString()!;

        Estado(await AccesoAsync(admin)).ShouldBe("SinAcceso");

        var codigo = await CrearAccesoAsync(admin, conductor.Id);
        var pendiente = await AccesoAsync(admin);
        Estado(pendiente).ShouldBe("Pendiente");
        pendiente!.Value.GetProperty("codigoVenceEn").ValueKind.ShouldBe(JsonValueKind.String);

        using var cliente = new ClienteApi(_fabrica);
        (await IngresarAsync(cliente, conductor.Cedula, codigo)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await cliente.PostAsync("/api/conductor/auth/cambiar-clave", new { claveNueva = ClaveBuena })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var activo = await AccesoAsync(admin);
        Estado(activo).ShouldBe("Activo");
        activo!.Value.GetProperty("ultimoIngreso").ValueKind.ShouldBe(JsonValueKind.String);

        // El detalle trae lo mismo; el Revisor no ve nada del acceso.
        (await (await admin.GetAsync($"/api/conductores/{conductor.Id}")).JsonAsync()).GetProperty("accesoApp").GetProperty("estado").GetString()
            .ShouldBe("Activo");
        using var revisor = (await Sembrador.SesionAsync(_fabrica, Roles.Revisor)).Cliente;
        (await AccesoAsync(revisor)).ShouldBeNull();

        using var otro = new ClienteApi(_fabrica);
        for (var i = 0; i < 5; i++) await IngresarAsync(otro, conductor.Cedula, "clave equivocada " + i);
        Estado(await AccesoAsync(admin)).ShouldBe("Bloqueado");

        (await admin.EnviarAsync(HttpMethod.Delete, $"/api/conductores/{conductor.Id}/acceso")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        Estado(await AccesoAsync(admin)).ShouldBe("SinAcceso");
    }

    [Fact]
    public void EstadoAcceso_SinUsuario_Inactivo_Bloqueado_Pendiente_Activo()
    {
        var ahora = new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
        ConductoresController.EstadoAcceso(null, ahora).Estado.ShouldBe("SinAcceso");
        ConductoresController.EstadoAcceso(new Usuario { Activo = false }, ahora).Estado.ShouldBe("SinAcceso");
        ConductoresController.EstadoAcceso(new Usuario { Activo = true, LockoutEnd = ahora.AddMinutes(5) }, ahora).Estado.ShouldBe("Bloqueado");
        // Un bloqueo que ya venció no cuenta.
        ConductoresController.EstadoAcceso(new Usuario { Activo = true, DebeCambiarPassword = false, LockoutEnd = ahora.AddMinutes(-1) }, ahora)
            .Estado.ShouldBe("Activo");
        var pendiente = new Usuario { Activo = true };
        pendiente.IniciarPasswordTemporal(ahora.UtcDateTime, TimeSpan.FromHours(72));
        var estado = ConductoresController.EstadoAcceso(pendiente, ahora);
        estado.Estado.ShouldBe("Pendiente");
        estado.CodigoVenceEn.ShouldBe(ahora.UtcDateTime.AddHours(72));
    }

    [Fact]
    public async Task Soportes_EnLaRevision_DicenPorDondeLlegaron()
    {
        using var admin = await AdminAsync();
        var (cliente, conductor) = await ConductorListoAsync(admin);
        using var _c = cliente;
        var viajeId = await AbrirViajeAsync(cliente, conductor.Placa);
        (await GastoAsync(cliente, viajeId)).StatusCode.ShouldBe(HttpStatusCode.Created);

        var soportes = await (await admin.GetAsync($"/api/viajes/{viajeId}/soportes")).JsonAsync();
        soportes.GetProperty("soportes")[0].GetProperty("canal").GetString().ShouldBe("App");

        var soporte = new LogisticaBackend.Domain.Entities.Soporte { Origen = OrigenSoporte.AppConductor, SpItemId = 7 };
        SoportesController.CanalDe(soporte).ShouldBe("SharePoint");
        soporte.SpItemId = null;
        SoportesController.CanalDe(soporte).ShouldBe("App");
        soporte.Origen = OrigenSoporte.CargadoPorOficina;
        SoportesController.CanalDe(soporte).ShouldBe("Oficina");
    }

    // ------------------------------------------------------------------ lo de otro conductor: 404

    [Fact]
    public async Task ConductorA_NoVeNiTocaNadaDelConductorB()
    {
        using var admin = await AdminAsync();
        var (a, _) = await ConductorListoAsync(admin);
        var (b, conductorB) = await ConductorListoAsync(admin);
        using var _a = a;
        using var _b = b;
        var viajeB = await AbrirViajeAsync(b, conductorB.Placa);
        (await GastoAsync(b, viajeB)).StatusCode.ShouldBe(HttpStatusCode.Created);

        (await a.GetAsync($"/api/conductor/viajes/{viajeB}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await GastoAsync(a, viajeB)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await a.PostAsync($"/api/conductor/viajes/{viajeB}/cerrar", new { })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await a.GetAsync($"/api/conductor/viajes/{viajeB}/liquidacion.pdf")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await a.PostAsync("/api/conductor/reportes", new { tipo = "Otro", viajeId = viajeB, nota = "no es mío" })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var lista = await (await a.GetAsync("/api/conductor/viajes")).JsonAsync();
        lista.GetProperty("items").EnumerateArray().ShouldNotContain(v => v.GetProperty("id").GetInt32() == viajeB);

        // El 404 de un viaje ajeno es idéntico al de uno que no existe.
        var ajeno = Detalle(await (await a.GetAsync($"/api/conductor/viajes/{viajeB}")).JsonAsync());
        var inexistente = Detalle(await (await a.GetAsync("/api/conductor/viajes/999999999")).JsonAsync());
        ajeno.ShouldBe(inexistente);
        (await DbAsync(db => db.Soportes.CountAsync(s => s.ViajeId == viajeB))).ShouldBe(1);
    }

    [Fact]
    public async Task ElConductorIdDelCuerpo_SeIgnora()
    {
        using var admin = await AdminAsync();
        var (a, conductorA) = await ConductorListoAsync(admin);
        var otro = await CrearConductorAsync();
        using var _a = a;
        var r = await a.PostAsync("/api/conductor/viajes", new
        {
            conductorId = otro.Id, placa = conductorA.Placa, origen = "CALI", destino = "PASTO", cliente = "CLIENTE INVENTADO", flete = 1_000_000m,
        });
        r.StatusCode.ShouldBe(HttpStatusCode.Created, await r.Content.ReadAsStringAsync());
        var id = (await r.JsonAsync()).GetProperty("id").GetInt32();
        var viaje = await DbAsync(db => db.Viajes.AsNoTracking().FirstAsync(v => v.Id == id));
        viaje.ConductorId.ShouldBe(conductorA.Id);
        viaje.CanalCreacion.ShouldBe(CanalCreacionViaje.AppConductor);
        viaje.ModoLiquidacion.ShouldBe(ModoLiquidacion.Soportes);
        viaje.SpItemId.ShouldBeNull();
        viaje.AnticipoDeclarado.ShouldBeNull();
    }

    // ------------------------------------------------------------------ viajes y gastos

    [Fact]
    public async Task AbrirViaje_ConUnoAbierto_OPlacaOcupada_Responde409ConMensajeClaro()
    {
        using var admin = await AdminAsync();
        var (a, conductorA) = await ConductorListoAsync(admin);
        var (b, _) = await ConductorListoAsync(admin);
        using var _a = a;
        using var _b = b;
        await AbrirViajeAsync(a, conductorA.Placa);

        var otroDeA = await a.PostAsync("/api/conductor/viajes", new { placa = conductorA.Placa, origen = "X", destino = "Y", cliente = "Z", flete = 1m });
        otroDeA.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        Detalle(await otroDeA.JsonAsync()).ShouldStartWith("Ya tienes abierto el viaje");

        var placaOcupada = await b.PostAsync("/api/conductor/viajes", new { placa = conductorA.Placa, origen = "X", destino = "Y", cliente = "Z", flete = 1m });
        placaOcupada.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        Detalle(await placaOcupada.JsonAsync()).ShouldContain("ya tiene un viaje abierto");
    }

    [Fact]
    public async Task Gasto_EntraComoSoporteDeLaApp_SinElementoDeSharePoint_YLoLeeElLector()
    {
        var (cliente, conductor) = await ConductorListoAsync();
        using var _c = cliente;
        var viajeId = await AbrirViajeAsync(cliente, conductor.Placa);
        var foto = ImagenesQr.FotoConQr("https://catalogo-vpfe.dian.gov.co/document/searchqr?documentkey=" + new string('a', 96));
        var r = await GastoAsync(cliente, viajeId, foto, tipo: "FacturaElectronica");
        r.StatusCode.ShouldBe(HttpStatusCode.Created, await r.Content.ReadAsStringAsync());
        var dto = await r.JsonAsync();
        dto.GetProperty("estado").GetString().ShouldBe("Recibido");
        dto.GetProperty("canal").GetString().ShouldBe("App");

        var soporte = await DbAsync(db => db.Soportes.AsNoTracking().Include(s => s.Archivos).FirstAsync(s => s.ViajeId == viajeId));
        soporte.Origen.ShouldBe(OrigenSoporte.AppConductor);
        soporte.SpItemId.ShouldBeNull();
        soporte.CanalRecepcion.ShouldBeNull();
        soporte.CategoriaConductor.ShouldBe("Peajes");
        soporte.SnapshotOriginal.ShouldContain(soporte.Archivos.Single().Sha256);
        // La foto se guarda tal cual: mismo SHA-256 que lo enviado.
        soporte.Archivos.Single().Sha256.ShouldBe(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(foto)));

        await Sembrador.EnScopeAsync(_fabrica, sp => sp.GetRequiredService<LectorSoportes>().LeerPendientesAsync(50));
        var leido = await DbAsync(db => db.Soportes.AsNoTracking().FirstAsync(s => s.Id == soporte.Id));
        leido.Estado.ShouldBe(EstadoSoporte.Leido);

        var detalle = await (await cliente.GetAsync($"/api/conductor/viajes/{viajeId}")).JsonAsync();
        detalle.GetProperty("soportes")[0].GetProperty("estado").GetString().ShouldBe("EnRevision");
    }

    [Fact]
    public async Task Gasto_MismaClaveDeIdempotencia_NoDuplica()
    {
        var (cliente, conductor) = await ConductorListoAsync();
        using var _c = cliente;
        var viajeId = await AbrirViajeAsync(cliente, conductor.Placa);
        var foto = ImagenesQr.FotoDeSemilla("idempotencia-" + Guid.NewGuid());
        var clave = Guid.NewGuid().ToString();
        var primero = await GastoAsync(cliente, viajeId, foto, clave);
        var segundo = await GastoAsync(cliente, viajeId, foto, clave);
        primero.StatusCode.ShouldBe(HttpStatusCode.Created);
        segundo.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await segundo.JsonAsync()).GetProperty("id").GetInt32().ShouldBe((await primero.JsonAsync()).GetProperty("id").GetInt32());
        (await DbAsync(db => db.Soportes.CountAsync(s => s.ViajeId == viajeId))).ShouldBe(1);

        // Sin la clave, se rechaza.
        if (cliente.TokenCsrf is null) await cliente.PedirTokenCsrfAsync();
        var sinClave = new HttpRequestMessage(HttpMethod.Post, $"/api/conductor/viajes/{viajeId}/soportes") { Content = new MultipartFormDataContent() };
        sinClave.Headers.Add(ConfiguracionAntiforgery.NombreEncabezado, cliente.TokenCsrf);
        (await cliente.Http.SendAsync(sinClave)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Gasto_TipoFalso_ViajeAprobado_YViajeDeLaOficinaConPlanilla()
    {
        var (cliente, conductor) = await ConductorListoAsync();
        using var _c = cliente;
        var viajeId = await AbrirViajeAsync(cliente, conductor.Placa);

        var falso = await GastoAsync(cliente, viajeId, "%PDF-1.4 no es una foto"u8.ToArray());
        falso.StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
        var pdf = await GastoAsync(cliente, viajeId, ImagenesQr.PdfConQr("x"), tipoContenido: "image/jpeg");
        pdf.StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
        // HEIC: no hay con qué convertirlo con licencia permitida, así que se rechaza diciendo qué hacer.
        byte[] heic = [0x00, 0x00, 0x00, 0x18, .."ftypheic"u8, 0x00, 0x00, 0x00, 0x00, .. new byte[64]];
        var iphone = await GastoAsync(cliente, viajeId, heic, tipoContenido: "image/heic");
        iphone.StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
        Detalle(await iphone.JsonAsync()).ShouldBe(ConductorAppController.MensajeHeic);
        (await DbAsync(db => db.Soportes.CountAsync(s => s.ViajeId == viajeId))).ShouldBe(0);

        await DbAsync(db => db.Viajes.Where(v => v.Id == viajeId).ExecuteUpdateAsync(s => s.SetProperty(v => v.Estado, EstadoViaje.Aprobado)));
        var aprobado = await GastoAsync(cliente, viajeId);
        aprobado.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        Detalle(await aprobado.JsonAsync()).ShouldBe(ConductorAppController.MensajeViajeCerrado);

        await DbAsync(db => db.Viajes.Where(v => v.Id == viajeId).ExecuteUpdateAsync(s => s
            .SetProperty(v => v.Estado, EstadoViaje.Abierto).SetProperty(v => v.ModoLiquidacion, ModoLiquidacion.Planilla)));
        var planilla = await GastoAsync(cliente, viajeId);
        planilla.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        Detalle(await planilla.JsonAsync()).ShouldBe(ConductorAppController.MensajeViajeConPlanilla);
    }

    [Fact]
    public async Task Cerrar_PasaARevision_ElDeLaOficinaNo_YLaLiquidacionEsperaLaAprobacion()
    {
        var (cliente, conductor) = await ConductorListoAsync();
        using var _c = cliente;
        var viajeId = await AbrirViajeAsync(cliente, conductor.Placa);
        (await cliente.GetAsync($"/api/conductor/viajes/{viajeId}/liquidacion.pdf")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var r = await cliente.PostAsync($"/api/conductor/viajes/{viajeId}/cerrar", new { });
        r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
        (await r.JsonAsync()).GetProperty("estado").GetString().ShouldBe("EnRevision");
        (await cliente.PostAsync($"/api/conductor/viajes/{viajeId}/cerrar", new { })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        // En revisión todavía recibe gastos (como en la app).
        (await GastoAsync(cliente, viajeId)).StatusCode.ShouldBe(HttpStatusCode.Created);

        await DbAsync(db => db.Viajes.Where(v => v.Id == viajeId).ExecuteUpdateAsync(s => s
            .SetProperty(v => v.Estado, EstadoViaje.Abierto).SetProperty(v => v.CanalCreacion, CanalCreacionViaje.Panel)));
        var oficina = await cliente.PostAsync($"/api/conductor/viajes/{viajeId}/cerrar", new { });
        oficina.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        Detalle(await oficina.JsonAsync()).ShouldBe(ConductorAppController.MensajeCerrarOficina);
    }

    [Fact]
    public async Task Reporte_QuedaPendiente_SinElementoDeSharePoint_YSeListaConSuRespuesta()
    {
        var (cliente, conductor) = await ConductorListoAsync();
        using var _c = cliente;
        var viajeId = await AbrirViajeAsync(cliente, conductor.Placa);
        var r = await cliente.PostAsync("/api/conductor/reportes", new { tipo = "TrasladoFaltante", viajeId, valor = 200_000m, nota = "No me llegó un giro." });
        r.StatusCode.ShouldBe(HttpStatusCode.Created, await r.Content.ReadAsStringAsync());
        var reporte = await DbAsync(db => db.ReportesConductor.AsNoTracking().FirstAsync(x => x.ViajeId == viajeId));
        reporte.SpItemId.ShouldBeNull();
        reporte.ConductorId.ShouldBe(conductor.Id);
        reporte.Estado.ShouldBe(EstadoReporteConductor.Pendiente);
        var lista = await (await cliente.GetAsync("/api/conductor/reportes")).JsonAsync();
        lista.EnumerateArray().ShouldContain(x => x.GetProperty("id").GetInt32() == reporte.Id);
    }

    [Fact]
    public async Task Salir_RevocaLaSesion()
    {
        var (cliente, _) = await ConductorListoAsync();
        using var _c = cliente;
        var cookie = cliente.Cookies.GetCookies(ClienteApi.Base)[SesionConductor.NombreCookie]!.Value;
        (await cliente.PostAsync("/api/conductor/auth/salir")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await cliente.GetAsync("/api/conductor/perfil")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        // La cookie anterior, copiada antes de salir, ya no sirve.
        using var copia = new ClienteApi(_fabrica);
        copia.Cookies.Add(ClienteApi.Base, new Cookie(SesionConductor.NombreCookie, cookie, "/") { Secure = true });
        (await copia.GetAsync("/api/conductor/perfil")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
