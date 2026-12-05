using System.Net;
using System.Text.Json;
using LogisticaBackend.Data;
using LogisticaBackend.Services;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace LogisticaBackend.Tests.Integracion.Infraestructura;

/// <summary>
/// Fase 3, bloque 3: un viaje en modo Soportes no se aprueba con alertas abiertas, y en rojo solo lo
/// aprueba un Administrador con justificación. Para las pruebas que solo necesitan el viaje aprobado,
/// el Administrador acepta todas las alertas abiertas por la API y aprueba.
/// </summary>
public static class AprobacionPruebas
{
    /// <summary>
    /// Reevalúa las alertas como lo haría cualquier cambio (para viajes sembrados directo en la base,
    /// que no pasaron por los enganches).
    /// </summary>
    public static Task ReevaluarAsync(FabricaApi fabrica, int viajeId) => Sembrador.EnScopeAsync(fabrica, async sp =>
    {
        var db = sp.GetRequiredService<AppDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync();
        await sp.GetRequiredService<BloqueoViaje>().TomarViajeAsync(viajeId);
        await sp.GetRequiredService<IReevaluadorAlertas>().ReevaluarAsync(viajeId);
        await tx.CommitAsync();
        return true;
    });

    public static async Task DecidirTodasAsync(ClienteApi administrador, int viajeId, string decision = "Aceptar")
    {
        var alertas = await (await administrador.GetAsync($"/api/viajes/{viajeId}/alertas")).JsonAsync();
        foreach (var a in alertas.GetProperty("alertas").EnumerateArray().Where(a => a.GetProperty("estado").GetString() == "Abierta"))
        {
            var r = await administrador.PostAsync($"/api/viajes/{viajeId}/alertas/{a.GetProperty("id").GetInt64()}/decidir",
                new { decision, comentario = "Revisada en la prueba.", version = a.GetProperty("version").GetUInt32() });
            r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
        }
    }

    /// <summary>Acepta las alertas abiertas y aprueba (con justificación, por si quedó en rojo). Devuelve la respuesta de aprobar.</summary>
    public static async Task<HttpResponseMessage> AprobarAsync(ClienteApi administrador, int viajeId, FabricaApi? fabrica = null)
    {
        if (fabrica is not null) await ReevaluarAsync(fabrica, viajeId);
        await DecidirTodasAsync(administrador, viajeId);
        return await administrador.PostAsync($"/api/viajes/{viajeId}/aprobar", new { justificacion = "Revisado y aprobado en la prueba." });
    }

    public static async Task<JsonElement> AprobarOkAsync(ClienteApi administrador, int viajeId, FabricaApi? fabrica = null)
    {
        var r = await AprobarAsync(administrador, viajeId, fabrica);
        r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
        return await r.JsonAsync();
    }
}
