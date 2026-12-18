using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace LogisticaBackend.Services.Movi;

/// <summary>
/// Gemini por REST (generateContent con llamadas a funciones). Solo lo llama el backend: la clave nunca
/// llega al navegador y la CSP no cambia. Referencia: https://ai.google.dev/gemini-api/docs/function-calling
/// </summary>
public sealed class GeminiModeloMovi : IModeloMovi
{
    public const string NombreCliente = "gemini";

    private readonly IHttpClientFactory _clientes;
    private readonly IOptionsMonitor<GeminiOptions> _opciones;
    private readonly ILogger<GeminiModeloMovi> _log;

    public GeminiModeloMovi(IHttpClientFactory clientes, IOptionsMonitor<GeminiOptions> opciones, ILogger<GeminiModeloMovi> log)
    {
        _clientes = clientes;
        _opciones = opciones;
        _log = log;
    }

    public bool Disponible => !string.IsNullOrWhiteSpace(_opciones.CurrentValue.ApiKey);

    public async Task<RespuestaModelo> GenerarAsync(string instrucciones, IReadOnlyList<ParteConversacion> conversacion,
        IReadOnlyList<DeclaracionHerramienta> herramientas, CancellationToken cancellationToken)
    {
        var o = _opciones.CurrentValue;
        if (string.IsNullOrWhiteSpace(o.ApiKey)) throw new ModeloMoviException("Movi no tiene clave configurada.");

        var cuerpo = ArmarPeticion(instrucciones, conversacion, herramientas);
        using var peticion = new HttpRequestMessage(HttpMethod.Post,
            new Uri(new Uri(o.Endpoint), $"v1beta/models/{Uri.EscapeDataString(o.Modelo)}:generateContent"))
        {
            Content = JsonContent.Create(cuerpo),
        };
        peticion.Headers.Add("x-goog-api-key", o.ApiKey);

        using var tiempo = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        tiempo.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, o.TiempoMaximoSegundos)));
        HttpResponseMessage respuesta;
        try
        {
            respuesta = await _clientes.CreateClient(NombreCliente).SendAsync(peticion, tiempo.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new ModeloMoviException("Gemini no respondió.", ex);
        }

        using (respuesta)
        {
            if (!respuesta.IsSuccessStatusCode)
            {
                // Sin el cuerpo: puede repetir partes de la conversación.
                _log.LogWarning("Gemini respondió {Estado}.", (int)respuesta.StatusCode);
                throw new ModeloMoviException($"Gemini respondió {(int)respuesta.StatusCode}.");
            }
            var json = await respuesta.Content.ReadFromJsonAsync<JsonObject>(cancellationToken)
                ?? throw new ModeloMoviException("Gemini respondió vacío.");
            return LeerRespuesta(json);
        }
    }

    public static JsonObject ArmarPeticion(string instrucciones, IReadOnlyList<ParteConversacion> conversacion,
        IReadOnlyList<DeclaracionHerramienta> herramientas)
    {
        var contenidos = new JsonArray();
        string? rolActual = null;
        JsonArray? partesActuales = null;
        foreach (var parte in conversacion)
        {
            var (rol, nodo) = parte switch
            {
                TextoUsuario t => ("user", new JsonObject { ["text"] = t.Texto }),
                TextoModelo t => ("model", new JsonObject { ["text"] = t.Texto }),
                LlamadaHerramienta l => ("model", ParteLlamada(l)),
                ResultadoHerramienta r => ("user", new JsonObject
                {
                    ["functionResponse"] = new JsonObject { ["name"] = r.Nombre, ["response"] = r.Resultado.DeepClone() },
                }),
                _ => throw new InvalidOperationException("Parte de conversación desconocida."),
            };
            if (rol != rolActual)
            {
                partesActuales = new JsonArray();
                contenidos.Add(new JsonObject { ["role"] = rol, ["parts"] = partesActuales });
                rolActual = rol;
            }
            partesActuales!.Add(nodo);
        }

        var declaraciones = new JsonArray();
        foreach (var h in herramientas)
        {
            declaraciones.Add(new JsonObject
            {
                ["name"] = h.Nombre,
                ["description"] = h.Descripcion,
                ["parameters"] = h.Parametros.DeepClone(),
            });
        }

        return new JsonObject
        {
            ["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = instrucciones }) },
            ["contents"] = contenidos,
            ["tools"] = new JsonArray(new JsonObject { ["functionDeclarations"] = declaraciones }),
            ["generationConfig"] = new JsonObject { ["temperature"] = 0.2, ["maxOutputTokens"] = 1024 },
        };
    }

    private static JsonObject ParteLlamada(LlamadaHerramienta l)
    {
        var parte = new JsonObject { ["functionCall"] = new JsonObject { ["name"] = l.Nombre, ["args"] = l.Argumentos.DeepClone() } };
        if (l.Firma is not null) parte["thoughtSignature"] = l.Firma;
        return parte;
    }

    public static RespuestaModelo LeerRespuesta(JsonObject json)
    {
        var partes = json["candidates"]?[0]?["content"]?["parts"] as JsonArray;
        if (partes is null) throw new ModeloMoviException("Gemini no devolvió contenido.");

        var textos = new List<string>();
        var llamadas = new List<LlamadaHerramienta>();
        foreach (var parte in partes.OfType<JsonObject>())
        {
            if (parte["thought"]?.GetValue<bool>() == true) continue;
            if (parte["text"]?.GetValue<string>() is { } texto) textos.Add(texto);
            if (parte["functionCall"] is JsonObject llamada && llamada["name"]?.GetValue<string>() is { } nombre)
            {
                var argumentos = llamada["args"] as JsonObject ?? new JsonObject();
                llamadas.Add(new LlamadaHerramienta(nombre, (JsonObject)argumentos.DeepClone(), parte["thoughtSignature"]?.GetValue<string>()));
            }
        }
        var unido = string.Join("", textos).Trim();
        return new RespuestaModelo(unido.Length == 0 ? null : unido, llamadas);
    }
}
