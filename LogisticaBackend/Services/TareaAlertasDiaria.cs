using LogisticaBackend.Configuration;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LogisticaBackend.Services;

/// <summary>
/// Tarea diaria de alertas (fase 3, A13): reevalúa los viajes aprobados en modo Soportes, cada uno
/// en su propia transacción. Lo que depende del paso del tiempo (una partida que cumple el plazo
/// sin pago) solo cambia aquí; lo demás ya se reevalúa con cada cambio.
/// </summary>
public sealed class TareaAlertasDiaria(AppDbContext db, BloqueoViaje bloqueo, IReevaluadorAlertas reevaluador, ILogger<TareaAlertasDiaria> log)
{
    /// <summary>Devuelve cuántos viajes se reevaluaron sin error.</summary>
    public async Task<int> EjecutarAsync(CancellationToken cancellationToken = default)
    {
        var ids = await db.Viajes.AsNoTracking()
            .Where(v => v.ModoLiquidacion == ModoLiquidacion.Soportes && v.Estado == EstadoViaje.Aprobado)
            .OrderBy(v => v.Id).Select(v => v.Id)
            .ToListAsync(cancellationToken);

        var hechos = 0;
        foreach (var id in ids)
        {
            try
            {
                await using var transaccion = await db.Database.BeginTransactionAsync(cancellationToken);
                // Orden único: el conductor y el viaje antes de leer la partida y las alertas. Si mientras
                // tanto lo reabrieron, se reevalúa igual: el motor ve el estado final.
                if (await bloqueo.TomarViajeAsync(id, cancellationToken) is null) continue;
                await reevaluador.ReevaluarAsync(id, cancellationToken);
                await transaccion.CommitAsync(cancellationToken);
                hechos++;
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && cancellationToken.IsCancellationRequested))
            {
                log.LogWarning(ex, "No se pudieron reevaluar las alertas del viaje {ViajeId} en la tarea diaria.", id);
            }
            finally
            {
                db.ChangeTracker.Clear();
            }
        }
        return hechos;
    }
}

/// <summary>Corre <see cref="TareaAlertasDiaria"/> al arrancar y luego cada 24 horas. Se apaga con Alertas:TareaDiariaActiva = false.</summary>
public sealed class TareaAlertasDiariaWorker(IServiceScopeFactory scopes, ILogger<TareaAlertasDiariaWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var temporizador = new PeriodicTimer(TimeSpan.FromHours(24));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var hechos = await scope.ServiceProvider.GetRequiredService<TareaAlertasDiaria>().EjecutarAsync(stoppingToken);
                log.LogInformation("Tarea diaria de alertas: {Viajes} viajes aprobados reevaluados.", hechos);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogError(ex, "Falló la tarea diaria de alertas; se intenta de nuevo en 24 horas.");
            }
        }
        while (await temporizador.WaitForNextTickAsync(stoppingToken));
    }
}
