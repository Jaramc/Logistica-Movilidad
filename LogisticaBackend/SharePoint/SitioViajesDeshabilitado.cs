namespace LogisticaBackend.SharePoint;

/// <summary>Cómo quedó conectada la integración con SharePoint al arrancar.</summary>
public enum ModoSharePoint
{
    /// <summary>Habilitado = true: Graph y REST reales.</summary>
    Real,
    /// <summary>Habilitado = false fuera de Production: falso en memoria (desarrollo, pruebas y CI).</summary>
    Falso,
    /// <summary>Habilitado = false en Production: no se habla con nadie y el worker no se inicia.</summary>
    Deshabilitado
}

/// <summary>Estado de la integración, para el worker (bloque 5) y el indicador del encabezado (bloque 8).</summary>
public sealed record EstadoIntegracionSharePoint(ModoSharePoint Modo)
{
    public const string MensajeDeshabilitada = "Sincronización con SharePoint deshabilitada";

    /// <summary>El worker de sincronización y publicación solo corre en modo Real o Falso.</summary>
    public bool SincronizacionActiva => Modo != ModoSharePoint.Deshabilitado;
}

/// <summary>
/// Implementación de Production con SharePoint:Habilitado = false: no hace nada. Las lecturas
/// devuelven vacío y las escrituras se descartan; el worker ni siquiera se inicia en este modo.
/// </summary>
public sealed class SitioViajesDeshabilitado : ISitioViajes
{
    public Task<PaginaCambios> LeerCambiosAsync(ListaSitio lista, string? enlace, CancellationToken cancellationToken = default) =>
        Task.FromResult(new PaginaCambios([], null, enlace));

    public Task<ElementoSp?> LeerElementoAsync(ListaSitio lista, int id, CancellationToken cancellationToken = default) =>
        Task.FromResult<ElementoSp?>(null);

    public Task<IReadOnlyList<AdjuntoSp>> ListarAdjuntosAsync(ListaSitio lista, int id, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AdjuntoSp>>([]);

    public Task<IReadOnlyList<VersionSp>> ListarVersionesAsync(ListaSitio lista, int id, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<VersionSp>>([]);

    public Task<Stream> DescargarAdjuntoAsync(ListaSitio lista, int id, string nombreAdjunto, CancellationToken cancellationToken = default) =>
        throw new SitioViajesException(EstadoIntegracionSharePoint.MensajeDeshabilitada + ".");

    public Task ActualizarCamposAsync(ListaSitio lista, int id, IReadOnlyDictionary<string, object?> campos, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task<IReadOnlyDictionary<string, int>> ListarPlacasAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<string, int>>(new Dictionary<string, int>());

    public Task<int> CrearPlacaAsync(string placa, CancellationToken cancellationToken = default) =>
        throw new SitioViajesException(EstadoIntegracionSharePoint.MensajeDeshabilitada + ".");
}

/// <summary>Escribe la advertencia al arrancar cuando la integración quedó deshabilitada en Production.</summary>
public sealed class AvisoSharePointDeshabilitado(ILogger<AvisoSharePointDeshabilitado> log) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        log.LogWarning("{Mensaje}: SharePoint:Habilitado = false en Production. No se leen ni se publican datos del sitio Viajes.",
            EstadoIntegracionSharePoint.MensajeDeshabilitada);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
