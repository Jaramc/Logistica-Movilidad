using Microsoft.Extensions.Options;

namespace LogisticaBackend.SharePoint.Sincronizacion;

/// <summary>
/// Corre el ciclo de sincronización cada SharePoint:Sincronizacion:Intervalo (60 s por defecto).
/// Solo se registra si la integración está activa (modo Real o Falso) y la sincronización no se
/// apagó por configuración. Cada ciclo usa un scope nuevo; un ciclo que falla se registra en el
/// log y el siguiente vuelve a intentar.
/// </summary>
public sealed class SincronizacionSharePointWorker(
    IServiceScopeFactory scopes,
    IOptions<SharePointOptions> opciones,
    TimeProvider reloj,
    ILogger<SincronizacionSharePointWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var temporizador = new PeriodicTimer(opciones.Value.Sincronizacion.Intervalo, reloj);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var sincronizador = scope.ServiceProvider.GetRequiredService<SincronizadorSharePoint>();
                await sincronizador.EjecutarCicloAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Falló el ciclo de sincronización con SharePoint; se reintenta en el próximo.");
            }
        }
        while (await temporizador.WaitForNextTickAsync(stoppingToken));
    }
}
