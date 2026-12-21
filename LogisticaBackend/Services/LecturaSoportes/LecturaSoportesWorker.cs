using LogisticaBackend.Configuration;
using LogisticaBackend.Data;
using LogisticaBackend.SharePoint.Sincronizacion;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LogisticaBackend.Services.LecturaSoportes;

/// <summary>
/// Lee los soportes recibidos cada Lectura:Intervalo, con o sin SharePoint. Antes la lectura solo corría dentro del
/// ciclo de SharePoint; los soportes que carga la oficina (y los de la app web del conductor) no pasan por ahí.
/// Toma el mismo advisory lock que el ciclo de SharePoint: si el ciclo está corriendo (y ya lee), este turno no hace nada.
/// </summary>
public sealed class TurnoLecturaSoportes(AppDbContext db, LectorSoportes lector, ILogger<TurnoLecturaSoportes> log)
{
    public async Task<int?> EjecutarAsync(CancellationToken cancellationToken = default)
    {
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            var obtenido = await db.Database
                .SqlQuery<bool>($"SELECT pg_try_advisory_lock({SincronizadorSharePoint.ClaveBloqueo}) AS \"Value\"")
                .SingleAsync(cancellationToken);
            if (!obtenido)
            {
                log.LogDebug("Lectura de soportes omitida: el ciclo de SharePoint tiene el bloqueo.");
                return null;
            }
            try
            {
                return await lector.LeerPendientesAsync(SincronizadorSharePoint.LecturasPorCiclo, cancellationToken);
            }
            finally
            {
                await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_unlock({SincronizadorSharePoint.ClaveBloqueo})", CancellationToken.None);
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }
}

public sealed class LecturaSoportesWorker(IServiceScopeFactory scopes, IOptions<LecturaOptions> opciones, TimeProvider reloj,
    ILogger<LecturaSoportesWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var temporizador = new PeriodicTimer(opciones.Value.Intervalo, reloj);
        while (await temporizador.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<TurnoLecturaSoportes>().EjecutarAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Falló la lectura de soportes; se reintenta en el próximo turno.");
            }
        }
    }
}
