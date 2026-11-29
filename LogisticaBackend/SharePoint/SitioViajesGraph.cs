using System.Net;
using System.Text.Json;
using Microsoft.Graph;
using Microsoft.Graph.Models;
using Microsoft.Graph.Models.ODataErrors;
using Microsoft.Kiota.Abstractions;
using Polly.Timeout;

namespace LogisticaBackend.SharePoint;

/// <summary>
/// Implementación real: Graph v1.0 para elementos, delta y campos; REST de SharePoint para los
/// adjuntos (Graph no los maneja). Las dos van con el token de la app por certificado y con la
/// resiliencia de <see cref="ResilienciaSharePoint"/> en el HttpClient.
/// </summary>
public sealed class SitioViajesGraph : ISitioViajes
{
    private const string HostGraph = "https://graph.microsoft.com/";
    private static readonly string[] ExpandirCampos = ["fields"];

    private readonly GraphServiceClient _graph;
    private readonly HttpClient _rest;
    private readonly SharePointOptions _opciones;

    /// <param name="rest">HttpClient con BaseAddress = URL del sitio terminada en "/" y el token de SharePoint.</param>
    public SitioViajesGraph(GraphServiceClient graph, HttpClient rest, SharePointOptions opciones)
    {
        _graph = graph;
        _rest = rest;
        _opciones = opciones;
    }

    private Microsoft.Graph.Sites.Item.Lists.Item.ListItemRequestBuilder Lista(ListaSitio lista) =>
        _graph.Sites[_opciones.SitioId].Lists[_opciones.IdLista(lista)];

    public Task<PaginaCambios> LeerCambiosAsync(ListaSitio lista, string? enlace, CancellationToken cancellationToken = default) =>
        EjecutarAsync($"leer cambios de {lista}", async () =>
        {
            var delta = Lista(lista).Items.Delta;
            if (enlace is not null)
            {
                // El enlace sale de la base de datos o de la página anterior: solo se sigue si es de Graph.
                if (!enlace.StartsWith(HostGraph, StringComparison.OrdinalIgnoreCase))
                {
                    throw new SitioViajesException($"El enlace de cambios de {lista} no es de Graph.");
                }
                delta = delta.WithUrl(enlace);
            }

            var respuesta = enlace is null
                ? await delta.GetAsDeltaGetResponseAsync(c => c.QueryParameters.Expand = ExpandirCampos, cancellationToken)
                : await delta.GetAsDeltaGetResponseAsync(cancellationToken: cancellationToken);

            var elementos = (respuesta?.Value ?? []).Select(AElemento).OfType<ElementoSp>().ToList();
            return new PaginaCambios(elementos, respuesta?.OdataNextLink, respuesta?.OdataDeltaLink);
        }, cancellationToken);

    public Task<ElementoSp?> LeerElementoAsync(ListaSitio lista, int id, CancellationToken cancellationToken = default) =>
        EjecutarAsync($"leer el elemento {id} de {lista}", async () =>
        {
            try
            {
                var item = await Lista(lista).Items[id.ToString()].GetAsync(c => c.QueryParameters.Expand = ExpandirCampos, cancellationToken);
                return item is null ? null : AElemento(item);
            }
            catch (ODataError ex) when (ex.ResponseStatusCode == (int)HttpStatusCode.NotFound)
            {
                return null;
            }
        }, cancellationToken);

    public Task<IReadOnlyList<AdjuntoSp>> ListarAdjuntosAsync(ListaSitio lista, int id, CancellationToken cancellationToken = default) =>
        EjecutarAsync<IReadOnlyList<AdjuntoSp>>($"listar adjuntos del elemento {id} de {lista}", async () =>
        {
            using var respuesta = await _rest.GetAsync(RutaAdjuntos(lista, id), cancellationToken);
            await AsegurarExitoAsync(respuesta, cancellationToken);
            await using var cuerpo = await respuesta.Content.ReadAsStreamAsync(cancellationToken);
            using var json = await JsonDocument.ParseAsync(cuerpo, cancellationToken: cancellationToken);
            return json.RootElement.GetProperty("value").EnumerateArray()
                .Select(a => a.GetProperty("FileName").GetString())
                .OfType<string>()
                .Select(n => new AdjuntoSp(n))
                .ToList();
        }, cancellationToken);

    public Task<IReadOnlyList<VersionSp>> ListarVersionesAsync(ListaSitio lista, int id, CancellationToken cancellationToken = default) =>
        EjecutarAsync<IReadOnlyList<VersionSp>>($"listar las versiones del elemento {id} de {lista}", async () =>
        {
            var versiones = new List<VersionSp>();
            var builder = Lista(lista).Items[id.ToString()].Versions;
            var pagina = await builder.GetAsync(cancellationToken: cancellationToken);
            while (pagina is not null)
            {
                versiones.AddRange((pagina.Value ?? []).Select(v => new VersionSp(
                    v.Id ?? string.Empty,
                    v.LastModifiedDateTime,
                    Guid.TryParse(v.LastModifiedBy?.User?.Id, out var usuario) ? usuario : null)));
                if (pagina.OdataNextLink is not { } siguiente) break;
                pagina = await builder.WithUrl(siguiente).GetAsync(cancellationToken: cancellationToken);
            }
            return versiones;
        }, cancellationToken);

    public Task<Stream> DescargarAdjuntoAsync(ListaSitio lista, int id, string nombreAdjunto, CancellationToken cancellationToken = default) =>
        EjecutarAsync<Stream>($"descargar un adjunto del elemento {id} de {lista}", async () =>
        {
            // Comillas simples duplicadas (OData) y luego codificado para la URL.
            var nombre = Uri.EscapeDataString(nombreAdjunto.Replace("'", "''", StringComparison.Ordinal));
            var respuesta = await _rest.GetAsync($"{RutaAdjuntos(lista, id)}('{nombre}')/$value", HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            try
            {
                await AsegurarExitoAsync(respuesta, cancellationToken);
                // Se copia a memoria para liberar la conexión; el almacén aplica el tope de tamaño.
                var copia = new MemoryStream();
                await respuesta.Content.CopyToAsync(copia, cancellationToken);
                copia.Position = 0;
                return copia;
            }
            finally
            {
                respuesta.Dispose();
            }
        }, cancellationToken);

    public Task ActualizarCamposAsync(ListaSitio lista, int id, IReadOnlyDictionary<string, object?> campos, CancellationToken cancellationToken = default) =>
        EjecutarAsync($"actualizar el elemento {id} de {lista}", async () =>
        {
            var valores = new FieldValueSet { AdditionalData = campos.ToDictionary(c => c.Key, c => c.Value!) };
            await Lista(lista).Items[id.ToString()].Fields.PatchAsync(valores, cancellationToken: cancellationToken);
            return true;
        }, cancellationToken);

    public Task<IReadOnlyDictionary<string, int>> ListarPlacasAsync(CancellationToken cancellationToken = default) =>
        EjecutarAsync<IReadOnlyDictionary<string, int>>("listar placas", async () =>
        {
            var placas = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var items = Lista(ListaSitio.Placas).Items;
            var pagina = await items.GetAsync(c => c.QueryParameters.Expand = ExpandirCampos, cancellationToken);
            while (pagina is not null)
            {
                foreach (var e in (pagina.Value ?? []).Select(AElemento).OfType<ElementoSp>())
                {
                    if (MapeoSharePoint.Texto(e.Campos, CamposSp.Titulo) is { } placa) placas.TryAdd(placa, e.Id);
                }
                if (pagina.OdataNextLink is not { } siguiente) break;
                pagina = await items.WithUrl(siguiente).GetAsync(cancellationToken: cancellationToken);
            }
            return placas;
        }, cancellationToken);

    public Task<int> CrearPlacaAsync(string placa, CancellationToken cancellationToken = default) =>
        EjecutarAsync($"crear la placa {placa}", async () =>
        {
            var nuevo = new ListItem { Fields = new FieldValueSet { AdditionalData = new Dictionary<string, object> { [CamposSp.Titulo] = placa } } };
            var creado = await Lista(ListaSitio.Placas).Items.PostAsync(nuevo, cancellationToken: cancellationToken);
            return int.TryParse(creado?.Id, out var id) ? id : throw new SitioViajesException("SharePoint no devolvió el id de la placa creada.");
        }, cancellationToken);

    /// <summary>Convierte un ListItem de Graph en <see cref="ElementoSp"/>. Null si no trae un id numérico.</summary>
    public static ElementoSp? AElemento(ListItem item)
    {
        if (!int.TryParse(item.Id, out var id)) return null;
        Guid? creadoPor = Guid.TryParse(item.CreatedBy?.User?.Id, out var g) ? g : null;
        Guid? modificadoPor = Guid.TryParse(item.LastModifiedBy?.User?.Id, out var m) ? m : null;
        return new ElementoSp(
            id, creadoPor, item.CreatedDateTime, item.LastModifiedDateTime,
            Eliminado: item.Deleted is not null,
            MapeoSharePoint.Normalizar(item.Fields?.AdditionalData),
            modificadoPor);
    }

    private string RutaAdjuntos(ListaSitio lista, int id) =>
        $"_api/web/lists(guid'{Guid.Parse(_opciones.IdLista(lista)):D}')/items({id})/AttachmentFiles";

    private static async Task AsegurarExitoAsync(HttpResponseMessage respuesta, CancellationToken ct)
    {
        if (respuesta.IsSuccessStatusCode) return;
        // El cuerpo puede traer datos del elemento: no se copia al mensaje.
        await respuesta.Content.LoadIntoBufferAsync(ct);
        throw new SitioViajesException($"La REST de SharePoint respondió {(int)respuesta.StatusCode}.", (int)respuesta.StatusCode);
    }

    /// <summary>Traduce los errores de Graph, de red y de tiempo límite a <see cref="SitioViajesException"/>.</summary>
    private static async Task<T> EjecutarAsync<T>(string operacion, Func<Task<T>> accion, CancellationToken ct)
    {
        try
        {
            return await accion();
        }
        catch (SitioViajesException)
        {
            throw;
        }
        catch (ApiException ex)
        {
            throw new SitioViajesException($"No se pudo {operacion}: Graph respondió {ex.ResponseStatusCode}.", ex.ResponseStatusCode, ex);
        }
        catch (TimeoutRejectedException ex)
        {
            throw new SitioViajesException($"No se pudo {operacion}: se agotó el tiempo de espera.", null, ex);
        }
        catch (HttpRequestException ex)
        {
            throw new SitioViajesException($"No se pudo {operacion}: error de red.", (int?)ex.StatusCode, ex);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new SitioViajesException($"No se pudo {operacion}: se agotó el tiempo de espera.", null, ex);
        }
    }
}
