using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using LogisticaBackend.Auth;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Services;
using LogisticaBackend.SharePoint;
using LogisticaBackend.SharePoint.Sincronizacion;
using LogisticaBackend.Tests.Integracion.Infraestructura;
using LogisticaBackend.Tests.LecturaSoportes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace LogisticaBackend.Tests.Integracion;

/// <summary>
/// Ediciones ajenas en SharePoint (hallazgo H12 de las pruebas E2E): un cambio en un elemento de
/// Viajes, Soportes, Reportes o Perfiles solo se procesa si cada versión de usuario desde la última
/// procesada la hizo su creador. Si no, no se procesa, se audita como EdicionAjenaSharePoint una vez
/// por versión y, si es un soporte, también como SoporteSospechoso. En el tenant las listas solo dejan
/// editar lo propio, pero el backend se defiende solo.
/// </summary>
[Collection(ColeccionIntegracion.Nombre)]
public class EdicionesAjenasSharePointTests
{
    private readonly FabricaApi _fabrica;
    private readonly SitioViajesFalso _sitio;

    public EdicionesAjenasSharePointTests(PostgresFixture postgres)
    {
        _fabrica = Fabricas.SharePoint(postgres);
        _sitio = _fabrica.Services.GetRequiredService<SitioViajesFalso>();
        _sitio.FallarProximas(0);
    }

    // ------------------------------------------------------------------ auxiliares

    private Task CicloAsync() =>
        Sembrador.EnScopeAsync(_fabrica, sp => sp.GetRequiredService<SincronizadorSharePoint>().EjecutarCicloAsync());

    private Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> consulta) =>
        Sembrador.EnScopeAsync(_fabrica, sp => consulta(sp.GetRequiredService<AppDbContext>()));

    private async Task<Guid> ConductorAsync()
    {
        var oid = Guid.NewGuid();
        await DbAsync(async db =>
        {
            db.Conductores.Add(new Conductor
            {
                Codigo = $"J{Random.Shared.Next(1_000_000, 9_999_999)}", NombreCompleto = "CONDUCTOR EDICIONES AJENAS",
                Cedula = Random.Shared.Next(100_000_000, 999_999_999).ToString(), EntraObjectId = oid, CuentaMicrosoft = "conductor1@ejemplo.com",
            });
            return await db.SaveChangesAsync();
        });
        return oid;
    }

    /// <summary>Viaje abierto desde la app por el dueño y ya registrado en el sistema.</summary>
    private async Task<(int ViajeItem, int ViajeId)> ViajeAbiertoAsync(Guid dueno)
    {
        var letras = string.Concat(Enumerable.Range(0, 3).Select(_ => (char)('A' + Random.Shared.Next(26))));
        var placa = $"{letras}{Random.Shared.Next(0, 1000):000}";
        await DbAsync(async db =>
        {
            db.Vehiculos.Add(new Vehiculo { Placa = placa });
            return await db.SaveChangesAsync();
        });
        var placaItem = await _sitio.CrearPlacaAsync(placa);
        var viajeItem = _sitio.CrearComo(dueno, ListaSitio.Viajes, new Dictionary<string, object?>
        {
            [CamposSp.PlacaLookupId] = placaItem, [CamposSp.Origen] = "BOGOTA", [CamposSp.Destino] = "MEDELLIN",
            [CamposSp.Cliente] = "CLIENTE UNO", [CamposSp.Flete] = 3_000_000, [CamposSp.AnticipoDeclarado] = 0,
            [CamposSp.FechaInicio] = "2026-11-01T05:00:00Z", [CamposSp.EstadoApp] = CamposSp.EstadoAppAbierto,
        });
        await CicloAsync();
        var viajeId = await DbAsync(db => db.Viajes.Where(v => v.SpItemId == viajeItem).Select(v => v.Id).SingleAsync());
        return (viajeItem, viajeId);
    }

    private async Task<int> SoporteRecibidoAsync(Guid dueno, int viajeItem, [CallerMemberName] string prueba = "")
    {
        var item = _sitio.CrearComo(dueno, ListaSitio.Soportes, new Dictionary<string, object?>
        {
            [CamposSp.ViajeLookupId] = viajeItem, [CamposSp.Tipo] = "TiquetePeaje", [CamposSp.ValorConductor] = 18_700m,
            [CamposSp.Categoria] = "PEAJES",
        });
        _sitio.Adjuntar(ListaSitio.Soportes, item, "foto.jpg", ImagenesQr.FotoSinQr(prueba));
        _sitio.EditarComo(ListaSitio.Soportes, item, new Dictionary<string, object?> { [CamposSp.Listo] = true });
        return item;
    }

    /// <summary>Auditoría de un elemento: los ids de SharePoint se repiten entre listas, por eso va la entidad.</summary>
    private Task<List<JsonElement>> AuditoriaAsync(string accion, string entidad, int spItemId) => DbAsync(async db =>
        (await db.Auditoria.AsNoTracking().Where(a => a.Accion == accion && a.Entidad == entidad && a.EntidadId == spItemId.ToString()).ToListAsync())
            .Select(a => JsonDocument.Parse(a.Detalle!).RootElement.Clone()).ToList());

    private Task<string> EstadoViajeAsync(int viajeId) =>
        DbAsync(async db => (await db.Viajes.AsNoTracking().SingleAsync(v => v.Id == viajeId)).Estado.ToString());

    // ------------------------------------------------------------------ pruebas

    [Fact]
    public async Task Viaje_EnviadoARevisionPorOtroConductor_NoCambiaElEstadoYSeAuditaUnaVezPorVersion()
    {
        var dueno = await ConductorAsync();
        var intruso = await ConductorAsync();
        var (viajeItem, viajeId) = await ViajeAbiertoAsync(dueno);

        _sitio.Adjuntar(ListaSitio.Viajes, viajeItem, "planilla.jpg", ImagenesQr.FotoSinQr(), intruso);
        _sitio.EditarComo(ListaSitio.Viajes, viajeItem, new Dictionary<string, object?> { [CamposSp.EstadoApp] = CamposSp.EstadoAppEnviadoARevision }, intruso);
        await CicloAsync();

        (await EstadoViajeAsync(viajeId)).ShouldBe(nameof(EstadoViaje.Abierto));
        (await DbAsync(db => db.Planillas.AnyAsync(p => p.ViajeId == viajeId))).ShouldBeFalse();
        var auditoria = await AuditoriaAsync(AccionesAuditoria.EdicionAjenaSharePoint, "Viajes", viajeItem);
        auditoria.Count.ShouldBe(2); // una por versión: el adjunto y el cambio de estado
        auditoria.ShouldAllBe(d => d.GetProperty("lista").GetString() == "Viajes"
            && d.GetProperty("creadoPor").GetGuid() == dueno && d.GetProperty("editadoPor").GetGuid() == intruso);

        // El siguiente ciclo no repite la auditoría.
        _sitio.EditarComo(ListaSitio.Viajes, viajeItem, new Dictionary<string, object?> { [CamposSp.Cliente] = "OTRO" }, dueno);
        await CicloAsync();
        (await AuditoriaAsync(AccionesAuditoria.EdicionAjenaSharePoint, "Viajes", viajeItem)).Count.ShouldBe(2);
    }

    [Fact]
    public async Task Viaje_ElDuenoEditaDespuesDelAjeno_ElCambioAjenoIgualSeDetecta()
    {
        var dueno = await ConductorAsync();
        var intruso = await ConductorAsync();
        var (viajeItem, viajeId) = await ViajeAbiertoAsync(dueno);

        // El intruso lo envía a revisión y el dueño adjunta su planilla encima: lastModifiedBy es el dueño.
        _sitio.EditarComo(ListaSitio.Viajes, viajeItem, new Dictionary<string, object?> { [CamposSp.EstadoApp] = CamposSp.EstadoAppEnviadoARevision }, intruso);
        _sitio.Adjuntar(ListaSitio.Viajes, viajeItem, "planilla.jpg", ImagenesQr.FotoSinQr(), dueno);
        (await _sitio.LeerElementoAsync(ListaSitio.Viajes, viajeItem))!.ModificadoPor.ShouldBe(dueno);
        await CicloAsync();

        (await EstadoViajeAsync(viajeId)).ShouldBe(nameof(EstadoViaje.Abierto));
        var auditoria = await AuditoriaAsync(AccionesAuditoria.EdicionAjenaSharePoint, "Viajes", viajeItem);
        auditoria.Count.ShouldBe(1);
        auditoria[0].GetProperty("editadoPor").GetGuid().ShouldBe(intruso);
    }

    [Fact]
    public async Task Viaje_ElDuenoLoEnviaARevision_PasaAEnRevisionAunqueElBackendHayaEscritoEnElElemento()
    {
        var dueno = await ConductorAsync();
        var (viajeItem, viajeId) = await ViajeAbiertoAsync(dueno);
        // La publicación del ciclo anterior escribió IdSistema y MensajeSistema (versiones de la aplicación).
        (await _sitio.LeerElementoAsync(ListaSitio.Viajes, viajeItem))!.Campos.ShouldContainKey(CamposSp.IdSistema);

        _sitio.Adjuntar(ListaSitio.Viajes, viajeItem, "planilla.jpg", ImagenesQr.FotoSinQr(), dueno);
        _sitio.EditarComo(ListaSitio.Viajes, viajeItem, new Dictionary<string, object?> { [CamposSp.EstadoApp] = CamposSp.EstadoAppEnviadoARevision });
        await CicloAsync();

        (await EstadoViajeAsync(viajeId)).ShouldBe(nameof(EstadoViaje.EnRevision));
        (await AuditoriaAsync(AccionesAuditoria.EdicionAjenaSharePoint, "Viajes", viajeItem)).ShouldBeEmpty();
        (await DbAsync(db => db.VersionesSharePointProcesadas.SingleAsync(v => v.Lista == "Viajes" && v.SpItemId == viajeItem))).UltimaVersion.ShouldBeGreaterThan(1m);
    }

    [Fact]
    public async Task Soporte_EditadoPorOtroConductor_SeAuditaComoAjenoYSospechoso_SinTocarElSoporte()
    {
        var dueno = await ConductorAsync();
        var intruso = await ConductorAsync();
        var (viajeItem, _) = await ViajeAbiertoAsync(dueno);
        var item = await SoporteRecibidoAsync(dueno, viajeItem);
        await CicloAsync();

        _sitio.EditarComo(ListaSitio.Soportes, item, new Dictionary<string, object?> { [CamposSp.ValorConductor] = 999_999m }, intruso);
        await CicloAsync();

        var soporte = await DbAsync(db => db.Soportes.AsNoTracking().SingleAsync(s => s.SpItemId == item));
        soporte.ValorConductor.ShouldBe(18_700m);
        soporte.EditadoDespuesDeEnviar.ShouldBeFalse(); // el cambio ajeno no se procesó
        (await AuditoriaAsync(AccionesAuditoria.EdicionAjenaSharePoint, "Soportes", item)).Count.ShouldBe(1);
        (await AuditoriaAsync(AccionesAuditoria.SoporteSospechoso, "Soportes", item)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Soporte_ElDuenoLoEdita_SigueMarcandoseComoEditadoDespuesDeEnviar()
    {
        var dueno = await ConductorAsync();
        var (viajeItem, _) = await ViajeAbiertoAsync(dueno);
        var item = await SoporteRecibidoAsync(dueno, viajeItem);
        await CicloAsync();

        _sitio.EditarComo(ListaSitio.Soportes, item, new Dictionary<string, object?> { [CamposSp.ValorConductor] = 20_000m });
        await CicloAsync();

        (await DbAsync(db => db.Soportes.AsNoTracking().SingleAsync(s => s.SpItemId == item))).EditadoDespuesDeEnviar.ShouldBeTrue();
        (await AuditoriaAsync(AccionesAuditoria.EdicionAjenaSharePoint, "Soportes", item)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Soporte_EditadoPorOtroAntesDeLaPrimeraSincronizacion_NoSeRecibe()
    {
        var dueno = await ConductorAsync();
        var intruso = await ConductorAsync();
        var (viajeItem, _) = await ViajeAbiertoAsync(dueno);
        var item = _sitio.CrearComo(dueno, ListaSitio.Soportes, new Dictionary<string, object?>
        {
            [CamposSp.ViajeLookupId] = viajeItem, [CamposSp.Tipo] = "TiquetePeaje", [CamposSp.ValorConductor] = 18_700m, [CamposSp.Categoria] = "PEAJES",
        });
        _sitio.Adjuntar(ListaSitio.Soportes, item, "foto.jpg", ImagenesQr.FotoSinQr());
        _sitio.EditarComo(ListaSitio.Soportes, item, new Dictionary<string, object?> { [CamposSp.ValorConductor] = 999_999m }, intruso);
        _sitio.EditarComo(ListaSitio.Soportes, item, new Dictionary<string, object?> { [CamposSp.Listo] = true });
        await CicloAsync();

        (await DbAsync(db => db.Soportes.AnyAsync(s => s.SpItemId == item))).ShouldBeFalse();
        (await AuditoriaAsync(AccionesAuditoria.EdicionAjenaSharePoint, "Soportes", item)).Count.ShouldBe(1);
        (await AuditoriaAsync(AccionesAuditoria.SoporteSospechoso, "Soportes", item)).Count.ShouldBe(1);
    }

    [Theory]
    [InlineData(ListaSitio.Reportes)]
    [InlineData(ListaSitio.Perfiles)]
    public async Task ReporteOPerfil_EditadoPorOtroConductor_SeAudita(ListaSitio lista)
    {
        var dueno = await ConductorAsync();
        var intruso = await ConductorAsync();
        var campos = lista == ListaSitio.Reportes
            ? new Dictionary<string, object?> { [CamposSp.Tipo] = "Otro", [CamposSp.Nota] = "Falta un giro" }
            : new Dictionary<string, object?>();
        var item = _sitio.CrearComo(dueno, lista, campos);
        await CicloAsync();

        var sospechososAntes = await DbAsync(db => db.Auditoria.CountAsync(a => a.Accion == AccionesAuditoria.SoporteSospechoso));
        _sitio.EditarComo(lista, item, new Dictionary<string, object?> { [CamposSp.Nota] = "editado por otro" }, intruso);
        await CicloAsync();

        var auditoria = await AuditoriaAsync(AccionesAuditoria.EdicionAjenaSharePoint, lista.ToString(), item);
        auditoria.Count.ShouldBe(1);
        auditoria[0].GetProperty("lista").GetString().ShouldBe(lista.ToString());
        // Solo un soporte se marca también como sospechoso (los ids de SharePoint se repiten entre listas).
        (await DbAsync(db => db.Auditoria.CountAsync(a => a.Accion == AccionesAuditoria.SoporteSospechoso))).ShouldBe(sospechososAntes);
    }

    // ------------------------------------------------------------------ elementos detenidos

    private async Task<(int ViajeItem, int ViajeId, Guid Dueno, Guid Intruso)> ViajeDetenidoAsync([CallerMemberName] string prueba = "")
    {
        var dueno = await ConductorAsync();
        var intruso = await ConductorAsync();
        var (viajeItem, viajeId) = await ViajeAbiertoAsync(dueno);
        _sitio.Adjuntar(ListaSitio.Viajes, viajeItem, "planilla.jpg", ImagenesQr.FotoSinQr(prueba), intruso);
        _sitio.EditarComo(ListaSitio.Viajes, viajeItem, new Dictionary<string, object?> { [CamposSp.EstadoApp] = CamposSp.EstadoAppEnviadoARevision }, intruso);
        await CicloAsync();
        return (viajeItem, viajeId, dueno, intruso);
    }

    private static async Task<JsonElement?> DetenidoAsync(ClienteApi admin, string lista, int item)
    {
        var r = await admin.GetAsync("/api/sharepoint/detenidos");
        r.StatusCode.ShouldBe(HttpStatusCode.OK);
        var fila = (await r.JsonAsync()).EnumerateArray()
            .Where(d => d.GetProperty("lista").GetString() == lista && d.GetProperty("itemId").GetInt32() == item).ToList();
        return fila.Count == 0 ? null : fila.Single();
    }

    [Fact]
    public async Task Detenido_MuestraElAvisoAlDuenoYApareceEnLaLista_SinReescribirElAvisoEnCadaCiclo()
    {
        var (item, _, dueno, intruso) = await ViajeDetenidoAsync();
        _sitio.Campos(ListaSitio.Viajes, item)[CamposSp.MensajeSistema].ShouldBe(SincronizadorSharePoint.MensajeDetenido);
        SincronizadorSharePoint.MensajeDetenido.ShouldBe("Este elemento tiene un cambio que no hiciste. La administración lo está revisando.");

        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using var _a = admin;
        var fila = (await DetenidoAsync(admin, "Viajes", item)).ShouldNotBeNull();
        fila.GetProperty("duenoId").GetGuid().ShouldBe(dueno);
        fila.GetProperty("dueno").GetString()!.ShouldContain("CONDUCTOR EDICIONES AJENAS");
        fila.GetProperty("ediciones").GetArrayLength().ShouldBe(2);
        fila.GetProperty("ediciones").EnumerateArray().ShouldAllBe(x => x.GetProperty("editorId").GetGuid() == intruso
            && x.GetProperty("editor").GetString()!.Contains("CONDUCTOR EDICIONES AJENAS") && x.GetProperty("editadoEn").ValueKind == JsonValueKind.String);

        await CicloAsync();
        var escrituras = _sitio.Escrituras.Count(x => x.Lista == ListaSitio.Viajes && x.Id == item);
        await CicloAsync();
        await CicloAsync();
        _sitio.Escrituras.Count(x => x.Lista == ListaSitio.Viajes && x.Id == item).ShouldBe(escrituras);
        _sitio.Campos(ListaSitio.Viajes, item)[CamposSp.MensajeSistema].ShouldBe(SincronizadorSharePoint.MensajeDetenido);
    }

    [Theory]
    [InlineData(ListaSitio.Soportes, CamposSp.MotivoRechazo)]
    [InlineData(ListaSitio.Perfiles, CamposSp.SaldoTexto)]
    [InlineData(ListaSitio.Reportes, CamposSp.Respuesta)]
    public async Task Detenido_EnLasListasSinMensajeSistema_ElAvisoVaEnSuCampoYAlLiberarVuelveElValor(ListaSitio lista, string campo)
    {
        var dueno = await ConductorAsync();
        var intruso = await ConductorAsync();
        var (viajeItem, _) = await ViajeAbiertoAsync(dueno);
        var item = lista == ListaSitio.Soportes
            ? await SoporteRecibidoAsync(dueno, viajeItem)
            : _sitio.CrearComo(dueno, lista, lista == ListaSitio.Reportes ? new Dictionary<string, object?> { [CamposSp.Tipo] = "Otro" } : []);
        await CicloAsync();
        var valorNormal = _sitio.Campos(lista, item).GetValueOrDefault(campo);

        _sitio.EditarComo(lista, item, new Dictionary<string, object?> { [CamposSp.Nota] = "ajeno" }, intruso);
        await CicloAsync();
        _sitio.Campos(lista, item)[campo].ShouldBe(SincronizadorSharePoint.MensajeDetenido);

        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using var _a = admin;
        await LiberarAsync(admin, lista.ToString(), item);
        await CicloAsync();
        _sitio.Campos(lista, item).GetValueOrDefault(campo).ShouldBe(valorNormal);
        (await DetenidoAsync(admin, lista.ToString(), item)).ShouldBeNull();
    }

    private static async Task LiberarAsync(ClienteApi admin, string lista, int item)
    {
        var version = (await DetenidoAsync(admin, lista, item))!.Value.GetProperty("version").GetUInt32();
        var r = await admin.PostAsync($"/api/sharepoint/detenidos/{lista}/{item}/liberar", new { comentario = "Hablado con el dueño", version });
        r.StatusCode.ShouldBe(HttpStatusCode.NoContent, await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Liberar_ComoRevisor403_SinComentario422_ComoAdministradorSeProcesaEnElSiguienteCiclo()
    {
        var (item, viajeId, _, _) = await ViajeDetenidoAsync();
        var ruta = $"/api/sharepoint/detenidos/Viajes/{item}/liberar";
        var (admin, usuarioAdmin) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        var (revisor, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using var _a = admin;
        using var _r = revisor;
        var version = (await DetenidoAsync(admin, "Viajes", item))!.Value.GetProperty("version").GetUInt32();

        (await revisor.GetAsync("/api/sharepoint/detenidos")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await revisor.PostAsync(ruta, new { comentario = "ok", version })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await admin.PostAsync(ruta, new { version })).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await admin.PostAsync(ruta, new { comentario = "   ", version })).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await admin.PostAsync(ruta, new { comentario = "ok", version = version + 1 })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await admin.PostAsync("/api/sharepoint/detenidos/Placas/1/liberar", new { comentario = "ok", version })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        await CicloAsync();
        (await EstadoViajeAsync(viajeId)).ShouldBe(nameof(EstadoViaje.Abierto));
        (await AuditoriaAsync(AccionesAuditoria.ElementoSharePointLiberado, "Viajes", item)).ShouldBeEmpty();

        await LiberarAsync(admin, "Viajes", item);
        (await AuditoriaAsync(AccionesAuditoria.ElementoSharePointLiberado, "Viajes", item)).Single()
            .GetProperty("comentario").GetString().ShouldBe("Hablado con el dueño");
        (await DbAsync(db => db.Auditoria.SingleAsync(a => a.Accion == AccionesAuditoria.ElementoSharePointLiberado && a.Entidad == "Viajes" && a.EntidadId == item.ToString())))
            .UsuarioId.ShouldBe(usuarioAdmin.Id);

        // Sin que nadie vuelva a tocar el elemento: lo procesa el siguiente ciclo, tal como está.
        await CicloAsync();
        (await EstadoViajeAsync(viajeId)).ShouldBe(nameof(EstadoViaje.EnRevision));
        _sitio.Campos(ListaSitio.Viajes, item)[CamposSp.MensajeSistema].ShouldNotBe(SincronizadorSharePoint.MensajeDetenido);
        (await DetenidoAsync(admin, "Viajes", item)).ShouldBeNull();
        (await admin.PostAsync(ruta, new { comentario = "otra vez", version })).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // El enlace del panel: todo lo auditado de ese elemento.
        var auditoria = await (await admin.GetAsync($"/api/auditoria?entidad=Viajes&entidadId={item}")).JsonAsync();
        auditoria.GetProperty("totalCount").GetInt32().ShouldBe(3); // dos ediciones ajenas y la liberación
    }

    [Fact]
    public async Task Liberado_ConOtraEdicionAjenaAntesDelCiclo_SeVuelveADetener()
    {
        var (item, viajeId, _, intruso) = await ViajeDetenidoAsync();
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using var _a = admin;
        await LiberarAsync(admin, "Viajes", item);

        _sitio.EditarComo(ListaSitio.Viajes, item, new Dictionary<string, object?> { [CamposSp.Cliente] = "OTRO" }, intruso);
        await CicloAsync();

        (await EstadoViajeAsync(viajeId)).ShouldBe(nameof(EstadoViaje.Abierto));
        var fila = (await DetenidoAsync(admin, "Viajes", item)).ShouldNotBeNull();
        fila.GetProperty("ediciones").GetArrayLength().ShouldBe(1); // solo la que no se había revisado
        _sitio.Campos(ListaSitio.Viajes, item)[CamposSp.MensajeSistema].ShouldBe(SincronizadorSharePoint.MensajeDetenido);
    }

    [Fact]
    public async Task Liberado_ConSharePointCaido_QuedaPendienteYSeProcesaDespues()
    {
        var (item, viajeId, _, _) = await ViajeDetenidoAsync();
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using var _a = admin;
        await CicloAsync(); // vacía el delta: el aviso que escribió el backend también vuelve como cambio
        await LiberarAsync(admin, "Viajes", item);

        _sitio.FallarProximas(1, "LeerElemento");
        await CicloAsync();
        (await EstadoViajeAsync(viajeId)).ShouldBe(nameof(EstadoViaje.Abierto));
        await CicloAsync();
        (await EstadoViajeAsync(viajeId)).ShouldBe(nameof(EstadoViaje.EnRevision));
    }
}
