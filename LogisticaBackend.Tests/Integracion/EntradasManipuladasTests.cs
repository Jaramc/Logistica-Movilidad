using System.Net;
using System.Text;
using LogisticaBackend.Auth;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Tests.Integracion.Infraestructura;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace LogisticaBackend.Tests.Integracion;

/// <summary>
/// Auditoría de seguridad: lo que valida el panel se vuelve a validar en el servidor. Cada petición
/// llega directo a la API, como la mandaría alguien que se salta la interfaz, y ninguna cambia la base.
/// </summary>
[Collection(ColeccionIntegracion.Nombre)]
public class EntradasManipuladasTests
{
    private readonly FabricaApi _fabrica;

    public EntradasManipuladasTests(PostgresFixture postgres) => _fabrica = Fabricas.Principal(postgres);

    private async Task<int> CrearConductorAsync()
    {
        var cedula = Random.Shared.Next(100_000_000, 999_999_999).ToString();
        return await Sembrador.EnScopeAsync(_fabrica, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var conductor = new Conductor { Codigo = "C" + Guid.NewGuid().ToString("N")[..9].ToUpperInvariant(), NombreCompleto = "CONDUCTOR ENTRADAS", Cedula = cedula };
            db.Conductores.Add(conductor);
            await db.SaveChangesAsync();
            return conductor.Id;
        });
    }

    private Task<(int Movimientos, int Conductores)> ContarAsync(int conductorId) => Sembrador.EnScopeAsync(_fabrica, async sp =>
    {
        var db = sp.GetRequiredService<AppDbContext>();
        return (await db.MovimientosSaldo.CountAsync(m => m.ConductorId == conductorId), await db.Conductores.CountAsync());
    });

    [Fact]
    public async Task MontosFechasYTextosManipulados_Responden4xx_YNoCambianLaBase()
    {
        var conductorId = await CrearConductorAsync();
        var (cliente, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (cliente)
        {
            var antes = await ContarAsync(conductorId);
            var hoy = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd");
            var pagos = $"/api/conductores/{conductorId}/pagos";

            var casos = new (string Caso, Task<HttpResponseMessage> Respuesta)[]
            {
                ("pago de 0,001", cliente.PostAsync(pagos, new { viajeId = (int?)null, tipo = "PagoEmpresa", valor = 0.001m, fecha = hoy })),
                ("pago negativo", cliente.PostAsync(pagos, new { viajeId = (int?)null, tipo = "PagoEmpresa", valor = -5000m, fecha = hoy })),
                ("pago con 3 decimales", cliente.PostAsync(pagos, new { viajeId = (int?)null, tipo = "PagoEmpresa", valor = 1000.555m, fecha = hoy })),
                ("pago del año 2999", cliente.PostAsync(pagos, new { viajeId = (int?)null, tipo = "PagoEmpresa", valor = 1000m, fecha = "2999-01-01" })),
                ("pago del año 1900", cliente.PostAsync(pagos, new { viajeId = (int?)null, tipo = "PagoEmpresa", valor = 1000m, fecha = "1900-01-01" })),
                ("pago de tipo inventado", cliente.PostAsync(pagos, new { viajeId = (int?)null, tipo = "Regalo", valor = 1000m, fecha = hoy })),
                ("ajuste de 0", cliente.PostAsync($"/api/conductores/{conductorId}/ajustes", new { valor = 0m, justificacion = "x" })),
                ("ajuste de 0,001", cliente.PostAsync($"/api/conductores/{conductorId}/ajustes", new { valor = 0.001m, justificacion = "x" })),
                ("saldo inicial de 2999", cliente.PostAsync($"/api/conductores/{conductorId}/saldo-inicial", new { valor = 1000m, fechaCorte = "2999-01-01", justificacion = "x" })),
                ("nombre de ancho cero", cliente.PostAsync("/api/conductores", new { nombreCompleto = "\u200B\u2060", cedula = "123456789" })),
                ("nombre con NUL", cliente.PostAsync("/api/conductores", new { nombreCompleto = "a\u0000b", cedula = "123456780" })),
            };

            var fallas = new List<string>();
            foreach (var (caso, tarea) in casos)
            {
                var estado = (int)(await tarea).StatusCode;
                if (estado is not (400 or 422)) fallas.Add($"{caso} -> {estado}");
            }
            fallas.ShouldBeEmpty();

            (await ContarAsync(conductorId)).ShouldBe(antes);
        }
    }

    [Fact]
    public async Task PaginasYFechasExtremas_Responden422_NoErrorDelServidor()
    {
        var conductorId = await CrearConductorAsync();
        var (cliente, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (cliente)
        {
            var fallas = new List<string>();
            foreach (var ruta in new[]
            {
                "/api/viajes?pagina=2147483647&tamano=100",
                "/api/planillas?pagina=2147483647&tamano=100",
                "/api/auditoria?pagina=2147483647&tamano=100",
                "/api/auditoria?desde=0001-01-01&hasta=9999-12-31",
                "/api/viajes?desde=0001-01-01",
                "/api/viajes?medio=x&estado=99",
                "/api/planillas/descargar-consolidado?desde=9999-12-31&hasta=9999-12-31",
            })
            {
                var estado = (int)(await cliente.GetAsync(ruta)).StatusCode;
                if (estado != 422) fallas.Add($"{ruta} -> {estado}");
            }
            // Los movimientos recortan la página al máximo: lista vacía, no un desborde.
            var movimientos = await cliente.GetAsync($"/api/conductores/{conductorId}/movimientos?pagina=2147483647&tamano=100");
            if (movimientos.StatusCode != HttpStatusCode.OK) fallas.Add($"movimientos -> {(int)movimientos.StatusCode}");
            fallas.ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task NulEnLoginYEnFiltros_Es400_SinTocarLaBase()
    {
        using var anonimo = new ClienteApi(_fabrica);
        await anonimo.PedirTokenCsrfAsync();
        (await anonimo.PostAsync("/api/auth/login", new { email = "a\u0000b@x.co", password = "x" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var (cliente, _) = await Sembrador.SesionAsync(_fabrica, Roles.Consulta);
        using (cliente)
        {
            (await cliente.GetAsync("/api/viajes?placa=%00")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }
    }

    [Fact]
    public async Task CamposDeMas_NoSeAsignan()
    {
        var (cliente, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (cliente)
        {
            var cedula = Random.Shared.Next(100_000_000, 999_999_999).ToString();
            var r = await cliente.PostAsync("/api/conductores", new
            {
                nombreCompleto = "CONDUCTOR CAMPOS DE MAS",
                cedula,
                id = 987654,
                codigo = "HACK01",
                activo = false,
                saldo = 999_999_999m,
            });
            r.StatusCode.ShouldBe(HttpStatusCode.Created);

            var creado = await Sembrador.EnScopeAsync(_fabrica, sp =>
                sp.GetRequiredService<AppDbContext>().Conductores.AsNoTracking().SingleAsync(c => c.Cedula == cedula));
            creado.Id.ShouldNotBe(987654);
            creado.Codigo.ShouldNotBe("HACK01");
            creado.Activo.ShouldBeTrue();
            var movimientos = await Sembrador.EnScopeAsync(_fabrica, sp =>
                sp.GetRequiredService<AppDbContext>().MovimientosSaldo.CountAsync(m => m.ConductorId == creado.Id));
            movimientos.ShouldBe(0);
        }
    }

    [Fact]
    public async Task JsonEnorme_SeRechaza_YNoCreaNada()
    {
        var (cliente, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (cliente)
        {
            var enorme = "{\"nombreCompleto\":\"" + new string('a', 2 * 1024 * 1024) + "\",\"cedula\":\"123456781\"}";
            var peticion = new HttpRequestMessage(HttpMethod.Post, "/api/conductores")
            {
                Content = new StringContent(enorme, Encoding.UTF8, "application/json"),
            };
            peticion.Headers.Add(ConfiguracionAntiforgery.NombreEncabezado, cliente.TokenCsrf);
            var estado = (int)(await cliente.Http.SendAsync(peticion)).StatusCode;
            // Con Kestrel es 413 (MaxRequestBodySize = 1 MB, verificado en ProteccionEndpointsTests y en
            // e2e/ataque); TestServer no aplica ese límite, así que aquí lo frena la validación (422).
            estado.ShouldBeOneOf(400, 413, 422);
            (await Sembrador.EnScopeAsync(_fabrica, sp =>
                sp.GetRequiredService<AppDbContext>().Conductores.CountAsync(c => c.Cedula == "123456781"))).ShouldBe(0);
        }
    }

    [Fact]
    public async Task TokenAntiforgeryPorHttp_Es400_No500()
    {
        using var http = _fabrica.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("http://api.logistica.test"),
            AllowAutoRedirect = false,
        });
        var r = await http.GetAsync("/api/auth/antiforgery");
        ((int)r.StatusCode).ShouldBeLessThan(500);
    }
}
