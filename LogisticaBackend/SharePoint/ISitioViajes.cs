namespace LogisticaBackend.SharePoint;

/// <summary>Listas del sitio Viajes.</summary>
public enum ListaSitio
{
    Placas,
    Viajes,
    Soportes,
    Perfiles,
    Reportes
}

/// <summary>
/// Un elemento de una lista, con los campos ya normalizados a tipos simples: string, decimal,
/// bool o null. Los campos de búsqueda llegan como "{Nombre}LookupId" (decimal).
/// </summary>
/// <param name="CreadoPor">Id de objeto de Entra de quien creó el elemento (createdBy.user.id).</param>
/// <param name="Eliminado">true si el delta lo reporta como borrado (en ese caso los campos vienen vacíos).</param>
/// <param name="ModificadoPor">
/// Usuario del último cambio (lastModifiedBy.user.id). Null si lo hizo una aplicación, como el
/// propio backend: así la sincronización distingue sus escrituras de las del conductor.
/// </param>
public record ElementoSp(
    int Id,
    Guid? CreadoPor,
    DateTimeOffset? CreadoEn,
    DateTimeOffset? ModificadoEn,
    bool Eliminado,
    IReadOnlyDictionary<string, object?> Campos,
    Guid? ModificadoPor = null);

/// <summary>Una página de cambios de una lista.</summary>
/// <param name="SiguientePagina">Enlace a la página siguiente, o null si es la última.</param>
/// <param name="DeltaLink">Solo en la última página: enlace para pedir los cambios posteriores.</param>
public record PaginaCambios(IReadOnlyList<ElementoSp> Elementos, string? SiguientePagina, string? DeltaLink);

public record AdjuntoSp(string Nombre);

/// <summary>Versión del historial de un elemento.</summary>
/// <param name="ModificadoPor">Usuario que hizo esa versión; null si la hizo una aplicación (el backend).</param>
public record VersionSp(string Id, DateTimeOffset? ModificadoEn, Guid? ModificadoPor);

/// <summary>
/// Error al hablar con SharePoint después de agotar los reintentos. <see cref="EsLimite"/> indica
/// que el servicio pidió esperar (429 o 503): el siguiente ciclo lo vuelve a intentar.
/// </summary>
public class SitioViajesException(string mensaje, int? codigoHttp = null, Exception? interna = null)
    : Exception(mensaje, interna)
{
    public int? CodigoHttp { get; } = codigoHttp;
    public bool EsLimite => CodigoHttp is 429 or 503;
}

/// <summary>
/// Lo mínimo que la sincronización (bloque 5) y la publicación (bloque 7) necesitan del sitio
/// Viajes. La implementación real usa Graph y la REST de SharePoint; con SharePoint:Habilitado =
/// false se registra <see cref="SitioViajesFalso"/>.
/// </summary>
public interface ISitioViajes
{
    /// <summary>
    /// Lee una página de cambios. <paramref name="enlace"/> es null para empezar desde cero, o el
    /// <see cref="PaginaCambios.SiguientePagina"/> / <see cref="PaginaCambios.DeltaLink"/> anterior.
    /// </summary>
    Task<PaginaCambios> LeerCambiosAsync(ListaSitio lista, string? enlace, CancellationToken cancellationToken = default);

    /// <summary>Lee un elemento. Null si no existe.</summary>
    Task<ElementoSp?> LeerElementoAsync(ListaSitio lista, int id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AdjuntoSp>> ListarAdjuntosAsync(ListaSitio lista, int id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Historial de versiones del elemento (GET …/items/{id}/versions). Sirve para saber si un
    /// usuario lo cambió aunque la última escritura haya sido del backend.
    /// </summary>
    Task<IReadOnlyList<VersionSp>> ListarVersionesAsync(ListaSitio lista, int id, CancellationToken cancellationToken = default);

    /// <summary>Descarga un adjunto. Quien llama debe cerrar el stream.</summary>
    Task<Stream> DescargarAdjuntoAsync(ListaSitio lista, int id, string nombreAdjunto, CancellationToken cancellationToken = default);

    /// <summary>Actualiza solo los campos indicados del elemento.</summary>
    Task ActualizarCamposAsync(ListaSitio lista, int id, IReadOnlyDictionary<string, object?> campos, CancellationToken cancellationToken = default);

    /// <summary>Placas de la lista Placas (Title → id del elemento).</summary>
    Task<IReadOnlyDictionary<string, int>> ListarPlacasAsync(CancellationToken cancellationToken = default);

    /// <summary>Crea un elemento en Placas y devuelve su id.</summary>
    Task<int> CrearPlacaAsync(string placa, CancellationToken cancellationToken = default);
}
