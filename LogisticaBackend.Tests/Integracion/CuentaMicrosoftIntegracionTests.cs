using System.Net;
using System.Text.Json;
using LogisticaBackend.Auth;
using LogisticaBackend.Data;
using LogisticaBackend.Data.Configurations;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Services;
using LogisticaBackend.Tests.Integracion.Infraestructura;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;

namespace LogisticaBackend.Tests.Integracion;

/// <summary>Bloque 2 de la fase 2: vínculo del conductor con su cuenta de Microsoft 365 y campos nuevos del viaje.</summary>
[Collection(ColeccionIntegracion.Nombre)]
public class CuentaMicrosoftIntegracionTests
{
    private readonly FabricaApi _fabrica;

    public CuentaMicrosoftIntegracionTests(PostgresFixture postgres) => _fabrica = Fabricas.Principal(postgres);

    private static string CedulaPrueba() => Random.Shared.Next(100_000_000, 999_999_999).ToString();

    private static async Task<int> CrearConductorAsync(ClienteApi admin, string nombre)
    {
        var r = await admin.PostAsync("/api/conductores", new { nombreCompleto = nombre, cedula = CedulaPrueba() });
        r.StatusCode.ShouldBe(HttpStatusCode.Created, await r.Content.ReadAsStringAsync());
        return (await r.JsonAsync()).GetProperty("id").GetInt32();
    }

    private static Task<HttpResponseMessage> VincularAsync(ClienteApi cliente, int id, Guid? oid, string? cuenta) =>
        cliente.PutAsync($"/api/conductores/{id}/cuenta-microsoft", new { entraObjectId = oid, cuentaMicrosoft = cuenta });

    [Fact]
    public async Task Vincular_ComoAdministrador_GuardaEnMinusculasYAuditaSinUpn()
    {
        var (admin, usuario) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            var id = await CrearConductorAsync(admin, "CONDUCTOR CUENTA UNO");
            var oid = Guid.NewGuid();

            var r = await VincularAsync(admin, id, oid, "  Conductor1@Ejemplo.com ");
            r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
            var dto = await r.JsonAsync();
            dto.GetProperty("cuentaMicrosoft").GetString().ShouldBe("conductor1@ejemplo.com"); // el Administrador la ve completa
            dto.GetProperty("cuentaVinculada").GetBoolean().ShouldBeTrue();
            dto.TryGetProperty("entraObjectId", out _).ShouldBeFalse();

            var detalle = await Sembrador.EnScopeAsync(_fabrica, sp => sp.GetRequiredService<AppDbContext>().Auditoria
                .Where(a => a.UsuarioId == usuario.Id && a.Accion == AccionesAuditoria.CuentaMicrosoftVinculada && a.EntidadId == id.ToString())
                .Select(a => a.Detalle).SingleAsync());
            detalle.ShouldNotBeNull();
            detalle.ShouldContain(oid.ToString());
            detalle.ShouldNotContain("ejemplo.com");

            var quitar = await VincularAsync(admin, id, null, null);
            quitar.StatusCode.ShouldBe(HttpStatusCode.OK);
            var sinVinculo = await quitar.JsonAsync();
            sinVinculo.GetProperty("cuentaVinculada").GetBoolean().ShouldBeFalse();
            sinVinculo.GetProperty("cuentaMicrosoft").ValueKind.ShouldBe(JsonValueKind.Null);
        }
    }

    [Fact]
    public async Task Vincular_MismoIdEnOtroConductor_Devuelve409()
    {
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            var uno = await CrearConductorAsync(admin, "CONDUCTOR CUENTA DOS");
            var dos = await CrearConductorAsync(admin, "CONDUCTOR CUENTA TRES");
            var oid = Guid.NewGuid();

            (await VincularAsync(admin, uno, oid, "conductor2@ejemplo.com")).StatusCode.ShouldBe(HttpStatusCode.OK);
            var repetido = await VincularAsync(admin, dos, oid, "conductor3@ejemplo.com");
            repetido.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await repetido.JsonAsync()).GetProperty("errors").TryGetProperty("entraObjectId", out _).ShouldBeTrue();
        }
    }

    [Fact]
    public async Task Vincular_DatosIncompletos_Devuelve422()
    {
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            var id = await CrearConductorAsync(admin, "CONDUCTOR CUENTA CUATRO");
            (await VincularAsync(admin, id, Guid.NewGuid(), null)).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        }
    }

    [Fact]
    public async Task Vincular_ConductorInexistente_Devuelve404()
    {
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            (await VincularAsync(admin, 999_999, Guid.NewGuid(), "conductor9@ejemplo.com")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
    }

    [Theory]
    [InlineData(Roles.Revisor)]
    [InlineData(Roles.Consulta)]
    public async Task Vincular_OtroRol_Devuelve403(string rol)
    {
        int id;
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin) id = await CrearConductorAsync(admin, "CONDUCTOR CUENTA CINCO");

        var (cliente, _) = await Sembrador.SesionAsync(_fabrica, rol);
        using (cliente)
        {
            (await VincularAsync(cliente, id, Guid.NewGuid(), "conductor5@ejemplo.com")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }
    }

    [Fact]
    public async Task Cuenta_ComoRevisor_SaleEnmascarada()
    {
        int id;
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            id = await CrearConductorAsync(admin, "CONDUCTOR CUENTA SEIS");
            (await VincularAsync(admin, id, Guid.NewGuid(), "conductor6@ejemplo.com")).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var (revisor, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (revisor)
        {
            var dto = await (await revisor.GetAsync($"/api/conductores/{id}")).JsonAsync();
            dto.GetProperty("cuentaMicrosoft").GetString().ShouldBe("c•••••••••@ejemplo.com");
            dto.GetProperty("cuentaVinculada").GetBoolean().ShouldBeTrue();
        }
    }

    [Fact]
    public async Task Viaje_SpItemIdRepetido_LoRechazaLaBase()
    {
        var spItemId = Random.Shared.Next(1, int.MaxValue);
        var ex = await Should.ThrowAsync<DbUpdateException>(() => Sembrador.EnScopeAsync(_fabrica, async s =>
        {
            var db = s.GetRequiredService<AppDbContext>();
            db.Viajes.Add(await ViajeCerradoAsync(db, spItemId));
            await db.SaveChangesAsync();
            db.Viajes.Add(await ViajeCerradoAsync(db, spItemId));
            return await db.SaveChangesAsync();
        }));
        ex.InnerException.ShouldBeOfType<PostgresException>().ConstraintName.ShouldBe(RestriccionesCatalogos.ViajeSpItemIdUnico);
    }

    [Fact]
    public async Task Viaje_AnticipoDeclaradoNegativo_LoRechazaLaBase()
    {
        var ex = await Should.ThrowAsync<DbUpdateException>(() => Sembrador.EnScopeAsync(_fabrica, async s =>
        {
            var db = s.GetRequiredService<AppDbContext>();
            var viaje = await ViajeCerradoAsync(db, null);
            viaje.AnticipoDeclarado = -1m;
            db.Viajes.Add(viaje);
            return await db.SaveChangesAsync();
        }));
        ex.InnerException.ShouldBeOfType<PostgresException>().ConstraintName.ShouldBe(RestriccionesCatalogos.AnticipoDeclaradoNoNegativo);
    }

    /// <summary>Viaje aprobado (fuera de la regla de "un solo viaje abierto") con conductor y vehículo propios.</summary>
    private static async Task<Viaje> ViajeCerradoAsync(AppDbContext db, int? spItemId)
    {
        var sufijo = Random.Shared.Next(100_000, 999_999);
        var conductor = new Conductor { Codigo = $"T{sufijo}", NombreCompleto = "CONDUCTOR SP", Cedula = CedulaPrueba() };
        var letras = string.Concat(Enumerable.Range(0, 3).Select(_ => (char)('A' + Random.Shared.Next(26))));
        var vehiculo = new Vehiculo { Placa = $"{letras}{sufijo % 1000:000}" }; // formato AAA000 (CHECK de la base)
        db.AddRange(conductor, vehiculo);
        await db.SaveChangesAsync();
        return new Viaje
        {
            ConductorId = conductor.Id, VehiculoId = vehiculo.Id, Origen = "ORIGEN", Destino = "DESTINO", Cliente = "CLIENTE",
            FechaInicio = new DateOnly(2026, 11, 1), FechaFin = new DateOnly(2026, 11, 2), Estado = EstadoViaje.Aprobado,
            SpItemId = spItemId,
        };
    }
}
