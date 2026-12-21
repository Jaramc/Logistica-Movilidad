using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using LogisticaBackend.Auth;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Services;
using LogisticaBackend.Services.LecturaSoportes;
using LogisticaBackend.SharePoint;
using LogisticaBackend.SharePoint.Sincronizacion;
using LogisticaBackend.Tests.Integracion.Infraestructura;
using LogisticaBackend.Tests.LecturaSoportes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace LogisticaBackend.Tests.Integracion;

/// <summary>Bloque 8 de la fase 2: endpoints del panel para soportes, archivos, reportes y estado de la sincronización.</summary>
[Collection(ColeccionIntegracion.Nombre)]
public class PanelSoportesIntegracionTests
{
    private readonly FabricaApi _fabrica;
    private readonly SitioViajesFalso _sitio;

    public PanelSoportesIntegracionTests(PostgresFixture postgres)
    {
        _fabrica = Fabricas.SharePoint(postgres);
        _sitio = _fabrica.Services.GetRequiredService<SitioViajesFalso>();
        _fabrica.AzureSoportes.Disponible = true;
        _fabrica.AzureSoportes.FallarSiempre = null;
        _sitio.FallarProximas(0);
    }

    private Task CicloAsync() =>
        Sembrador.EnScopeAsync(_fabrica, sp => sp.GetRequiredService<SincronizadorSharePoint>().EjecutarCicloAsync());

    private Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> consulta) =>
        Sembrador.EnScopeAsync(_fabrica, sp => consulta(sp.GetRequiredService<AppDbContext>()));

    private sealed record Caso(int ConductorId, int ViajeId, int ViajeItem, int SoporteId, byte[] Foto, int ReporteId);

    /// <summary>Viaje de la app con un soporte leído por Azure (18.700), la foto de la planilla y un reporte.</summary>
    private async Task<Caso> CasoAsync([CallerMemberName] string prueba = "")
    {
        var oid = Guid.NewGuid();
        var placa = $"{string.Concat(Enumerable.Range(0, 3).Select(_ => (char)('A' + Random.Shared.Next(26))))}{Random.Shared.Next(0, 1000):000}";
        var conductorId = await DbAsync(async db =>
        {
            var c = new Conductor
            {
                Codigo = $"K{Random.Shared.Next(1_000_000, 9_999_999)}", NombreCompleto = "CONDUCTOR PANEL",
                Cedula = Random.Shared.Next(100_000_000, 999_999_999).ToString(), EntraObjectId = oid,
            };
            db.Conductores.Add(c);
            db.Vehiculos.Add(new Vehiculo { Placa = placa });
            await db.SaveChangesAsync();
            return c.Id;
        });
        var placaItem = await _sitio.CrearPlacaAsync(placa);
        var viajeItem = _sitio.CrearComo(oid, ListaSitio.Viajes, new Dictionary<string, object?>
        {
            [CamposSp.PlacaLookupId] = placaItem, [CamposSp.Origen] = "BOGOTA", [CamposSp.Destino] = "CALI", [CamposSp.Cliente] = "CLIENTE",
            [CamposSp.Flete] = 1_000_000, [CamposSp.FechaInicio] = "2026-11-01T05:00:00Z", [CamposSp.EstadoApp] = CamposSp.EstadoAppAbierto,
        });
        await CicloAsync();

        var foto = ImagenesQr.FotoSinQr(prueba);
        _fabrica.AzureSoportes.Programar(foto, new LecturaAzure(18_700m, "800197268-4", "PEAJE DE PRUEBA", new DateOnly(2026, 11, 2), 0.95m));
        var soporteItem = _sitio.CrearComo(oid, ListaSitio.Soportes, new Dictionary<string, object?>
        {
            [CamposSp.ViajeLookupId] = viajeItem, [CamposSp.Tipo] = "TiquetePeaje", [CamposSp.ValorConductor] = 20_000m, [CamposSp.Listo] = true,
        });
        _sitio.Adjuntar(ListaSitio.Soportes, soporteItem, "peaje.jpg", foto);
        _sitio.CrearComo(oid, ListaSitio.Reportes, new Dictionary<string, object?> { [CamposSp.Tipo] = "TrasladoFaltante", [CamposSp.Valor] = 100_000m });
        await CicloAsync();

        var viajeId = await DbAsync(db => db.Viajes.Where(v => v.SpItemId == viajeItem).Select(v => v.Id).SingleAsync());
        var soporteId = await DbAsync(db => db.Soportes.Where(s => s.SpItemId == soporteItem).Select(s => s.Id).SingleAsync());
        var reporteId = await DbAsync(db => db.ReportesConductor.Where(r => r.ConductorId == conductorId).Select(r => r.Id).SingleAsync());
        return new Caso(conductorId, viajeId, viajeItem, soporteId, foto, reporteId);
    }

    private static async Task<JsonElement> SoporteDe(ClienteApi cliente, int viajeId, int soporteId)
    {
        var lista = await (await cliente.GetAsync($"/api/viajes/{viajeId}/soportes")).JsonAsync();
        return lista.GetProperty("soportes").EnumerateArray().Single(s => s.GetProperty("id").GetInt32() == soporteId);
    }

    // ------------------------------------------------------------------ lista y archivos

    [Fact]
    public async Task SoportesDelViaje_TraeLecturaMarcasArchivosYTotales()
    {
        var c = await CasoAsync();
        var (consulta, _) = await Sembrador.SesionAsync(_fabrica, Roles.Consulta);
        using (consulta)
        {
            var r = await consulta.GetAsync($"/api/viajes/{c.ViajeId}/soportes");
            r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
            var json = await r.JsonAsync();
            json.GetProperty("totalAceptado").GetDecimal().ShouldBe(0m);
            json.GetProperty("totalPlanilla").ValueKind.ShouldBe(JsonValueKind.Null);

            var s = json.GetProperty("soportes").EnumerateArray().ShouldHaveSingleItem();
            s.GetProperty("tipo").GetString().ShouldBe("TiquetePeaje");
            s.GetProperty("estado").GetString().ShouldBe("Leido");
            s.GetProperty("valorConductor").GetDecimal().ShouldBe(20_000m);
            s.GetProperty("valorLeido").GetDecimal().ShouldBe(18_700m);
            s.GetProperty("nombreProveedor").GetString().ShouldBe("PEAJE DE PRUEBA");
            // Fase 3: la columna muestra las alertas vigentes del soporte (A16: 20.000 escrito, 18.700 leído).
            s.GetProperty("marcas").EnumerateArray().Select(m => m.GetProperty("tipo").GetString()).ShouldBe(["A16"]);
            var archivo = s.GetProperty("archivos").EnumerateArray().ShouldHaveSingleItem();
            archivo.GetProperty("original").GetBoolean().ShouldBeTrue();
            archivo.GetProperty("url").GetString().ShouldBe($"/api/soportes/{c.SoporteId}/archivos/{archivo.GetProperty("id").GetInt64()}");
        }
    }

    [Fact]
    public async Task Archivo_SeSirveConSuTipoNosniffEInline_YSoloConIdsDelSoporte()
    {
        var c = await CasoAsync();
        var archivoId = await DbAsync(db => db.SoporteArchivos.Where(a => a.SoporteId == c.SoporteId).Select(a => a.Id).SingleAsync());
        var (consulta, _) = await Sembrador.SesionAsync(_fabrica, Roles.Consulta);
        using (consulta)
        {
            var r = await consulta.GetAsync($"/api/soportes/{c.SoporteId}/archivos/{archivoId}");
            r.StatusCode.ShouldBe(HttpStatusCode.OK);
            r.Content.Headers.ContentType!.MediaType.ShouldBe("image/jpeg");
            r.Headers.GetValues("X-Content-Type-Options").ShouldContain("nosniff");
            r.Content.Headers.ContentDisposition!.DispositionType.ShouldBe("inline");
            (await r.Content.ReadAsByteArrayAsync()).ShouldBe(c.Foto);

            // El archivo no es de ese soporte (o de ese viaje): 404, aunque exista.
            (await consulta.GetAsync($"/api/soportes/{c.SoporteId + 100_000}/archivos/{archivoId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await consulta.GetAsync($"/api/viajes/{c.ViajeId}/archivos/{archivoId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        var anonimo = new ClienteApi(_fabrica);
        (await anonimo.GetAsync($"/api/soportes/{c.SoporteId}/archivos/{archivoId}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // ------------------------------------------------------------------ aceptar y rechazar

    [Fact]
    public async Task Aceptar_PorDefectoElValorLeido_ConAutorFechaAuditoriaYPublicacion()
    {
        var c = await CasoAsync();
        var (revisor, usuario) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (revisor)
        {
            var antes = await SoporteDe(revisor, c.ViajeId, c.SoporteId);
            var pendientesAntes = await DbAsync(db => db.PublicacionesPendientes.CountAsync(p => p.ConductorId == c.ConductorId && p.PublicadoEn == null));

            var r = await revisor.PostAsync($"/api/soportes/{c.SoporteId}/aceptar", new { version = antes.GetProperty("version").GetUInt32() });
            r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
            var s = await r.JsonAsync();
            s.GetProperty("estado").GetString().ShouldBe("Aceptado");
            s.GetProperty("valorAceptado").GetDecimal().ShouldBe(18_700m);
            s.GetProperty("aceptadoPor").GetString().ShouldNotBeNullOrWhiteSpace();
            s.GetProperty("aceptadoEn").ValueKind.ShouldNotBe(JsonValueKind.Null);

            (await (await revisor.GetAsync($"/api/viajes/{c.ViajeId}/soportes")).JsonAsync()).GetProperty("totalAceptado").GetDecimal().ShouldBe(18_700m);
            (await DbAsync(db => db.PublicacionesPendientes.CountAsync(p => p.ConductorId == c.ConductorId && p.PublicadoEn == null))).ShouldBe(pendientesAntes + 1);
            (await DbAsync(db => db.Auditoria.CountAsync(a => a.Accion == AccionesAuditoria.SoporteAceptado && a.EntidadId == c.SoporteId.ToString() && a.UsuarioId == usuario.Id)))
                .ShouldBe(1);
        }
    }

    [Fact]
    public async Task Aceptar_OtroValor_ExigeJustificacion()
    {
        var c = await CasoAsync();
        var (revisor, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (revisor)
        {
            var version = (await SoporteDe(revisor, c.ViajeId, c.SoporteId)).GetProperty("version").GetUInt32();

            var sin = await revisor.PostAsync($"/api/soportes/{c.SoporteId}/aceptar", new { valorAceptado = 20_000m, version });
            sin.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await sin.JsonAsync()).GetProperty("errors").TryGetProperty("justificacion", out _).ShouldBeTrue();

            var con = await revisor.PostAsync($"/api/soportes/{c.SoporteId}/aceptar",
                new { valorAceptado = 20_000m, justificacion = "El tiquete tiene un segundo peaje", version });
            con.StatusCode.ShouldBe(HttpStatusCode.OK, await con.Content.ReadAsStringAsync());
            var s = await con.JsonAsync();
            s.GetProperty("valorAceptado").GetDecimal().ShouldBe(20_000m);
            s.GetProperty("justificacionAceptacion").GetString().ShouldBe("El tiquete tiene un segundo peaje");
        }
    }

    [Fact]
    public async Task Rechazar_ExigeMotivo_YDejaElRechazoConAutor()
    {
        var c = await CasoAsync();
        var (revisor, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (revisor)
        {
            var version = (await SoporteDe(revisor, c.ViajeId, c.SoporteId)).GetProperty("version").GetUInt32();
            (await revisor.PostAsync($"/api/soportes/{c.SoporteId}/rechazar", new { motivo = "  ", version })).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

            var r = await revisor.PostAsync($"/api/soportes/{c.SoporteId}/rechazar", new { motivo = "Foto ilegible", version });
            r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
            var s = await r.JsonAsync();
            s.GetProperty("estado").GetString().ShouldBe("Rechazado");
            s.GetProperty("motivoRechazo").GetString().ShouldBe("Foto ilegible");
            s.GetProperty("rechazadoPor").GetString().ShouldNotBeNullOrWhiteSpace();
            s.GetProperty("valorAceptado").ValueKind.ShouldBe(JsonValueKind.Null);
        }
        (await DbAsync(db => db.Auditoria.CountAsync(a => a.Accion == AccionesAuditoria.SoporteRechazado && a.EntidadId == c.SoporteId.ToString()))).ShouldBe(1);
    }

    [Fact]
    public async Task Aceptar_ConVersionVieja_Devuelve409()
    {
        var c = await CasoAsync();
        var (revisor, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (revisor)
        {
            var version = (await SoporteDe(revisor, c.ViajeId, c.SoporteId)).GetProperty("version").GetUInt32();
            (await revisor.PostAsync($"/api/soportes/{c.SoporteId}/rechazar", new { motivo = "Primero", version })).StatusCode.ShouldBe(HttpStatusCode.OK);
            // Otra persona ya lo cambió: la versión que tenía este cliente quedó vieja.
            (await revisor.PostAsync($"/api/soportes/{c.SoporteId}/aceptar", new { version })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        }
    }

    [Fact]
    public async Task Aceptar_EnViajeAprobado_Devuelve409_YConsultaRecibe403()
    {
        var c = await CasoAsync();
        var version = await DbAsync(db => db.Soportes.Where(s => s.Id == c.SoporteId).Select(s => s.Version).SingleAsync());

        var (consulta, _) = await Sembrador.SesionAsync(_fabrica, Roles.Consulta);
        using (consulta)
        {
            (await consulta.PostAsync($"/api/soportes/{c.SoporteId}/aceptar", new { version })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        await DbAsync(db => db.Viajes.Where(v => v.Id == c.ViajeId).ExecuteUpdateAsync(u => u.SetProperty(v => v.Estado, EstadoViaje.Aprobado)));
        var (revisor, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (revisor)
        {
            (await revisor.PostAsync($"/api/soportes/{c.SoporteId}/aceptar", new { version })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await revisor.PostAsync($"/api/soportes/{c.SoporteId}/rechazar", new { motivo = "x", version })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        }
    }

    // ------------------------------------------------------------------ reportes y estado

    [Fact]
    public async Task Reportes_SeListanPendientesYSeResponden()
    {
        var c = await CasoAsync();
        var (revisor, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (revisor)
        {
            var lista = await (await revisor.GetAsync("/api/reportes-conductores")).JsonAsync();
            var reporte = lista.EnumerateArray().Single(r => r.GetProperty("id").GetInt32() == c.ReporteId);
            reporte.GetProperty("tipo").GetString().ShouldBe("TrasladoFaltante");
            reporte.GetProperty("conductorNombre").GetString().ShouldBe("CONDUCTOR PANEL");
            var version = reporte.GetProperty("version").GetUInt32();

            (await revisor.PostAsync($"/api/reportes-conductores/{c.ReporteId}/responder", new { respuesta = "", version }))
                .StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            var r = await revisor.PostAsync($"/api/reportes-conductores/{c.ReporteId}/responder", new { respuesta = "Ya se consignó el 03/11.", version });
            r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
            (await r.JsonAsync()).GetProperty("estado").GetString().ShouldBe("Atendido");

            (await revisor.PostAsync($"/api/reportes-conductores/{c.ReporteId}/responder", new { respuesta = "Otra", version }))
                .StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await (await revisor.GetAsync("/api/reportes-conductores")).JsonAsync()).EnumerateArray()
                .ShouldNotContain(x => x.GetProperty("id").GetInt32() == c.ReporteId);
        }

        await CicloAsync(); // la respuesta se publica al conductor
        var spItem = await DbAsync(db => db.ReportesConductor.Where(x => x.Id == c.ReporteId).Select(x => x.SpItemId!.Value).SingleAsync());
        _sitio.Campos(ListaSitio.Reportes, spItem)[CamposSp.Respuesta].ShouldBe("Ya se consignó el 03/11.");
        _sitio.Campos(ListaSitio.Reportes, spItem)[CamposSp.EstadoSistema].ShouldBe("Atendido");
    }

    [Fact]
    public async Task EstadoSincronizacion_SoloAdministrador()
    {
        await CicloAsync();
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            var r = await admin.GetAsync("/api/sharepoint/estado");
            r.StatusCode.ShouldBe(HttpStatusCode.OK);
            var json = await r.JsonAsync();
            json.GetProperty("modo").GetString().ShouldBe("Falso");
            json.GetProperty("mensaje").ValueKind.ShouldBe(JsonValueKind.Null);
            json.GetProperty("ultimaEjecucion").ValueKind.ShouldNotBe(JsonValueKind.Null);
            json.GetProperty("listas").GetArrayLength().ShouldBe(4);
        }
        var (revisor, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (revisor)
        {
            (await revisor.GetAsync("/api/sharepoint/estado")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }
    }
}
