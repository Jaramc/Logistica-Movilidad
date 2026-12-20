using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Messages;
using Microsoft.Extensions.Options;

namespace LogisticaBackend.Services.Movi;

/// <summary>
/// Claude con el SDK oficial de Anthropic. Solo lo llama el backend: la clave nunca llega al navegador y la CSP
/// no cambia. Para gastar poco: Haiku 5.5, sin razonamiento extendido, esfuerzo bajo, respuestas de máximo
/// 1.024 tokens y caché de las instrucciones y las herramientas (se repiten en cada pregunta y en cada ronda).
/// </summary>
public sealed class ClaudeModeloMovi : IModeloMovi
{
    private readonly IOptionsMonitor<ClaudeOptions> _opciones;
    private readonly ILogger<ClaudeModeloMovi> _log;
    private readonly object _candado = new();
    private (string Clave, int Segundos, AnthropicClient Cliente)? _cliente;

    public ClaudeModeloMovi(IOptionsMonitor<ClaudeOptions> opciones, ILogger<ClaudeModeloMovi> log)
    {
        _opciones = opciones;
        _log = log;
    }

    public bool Disponible => !string.IsNullOrWhiteSpace(_opciones.CurrentValue.ApiKey);

    public async Task<RespuestaModelo> GenerarAsync(string instrucciones, IReadOnlyList<ParteConversacion> conversacion,
        IReadOnlyList<DeclaracionHerramienta> herramientas, CancellationToken cancellationToken)
    {
        var o = _opciones.CurrentValue;
        if (string.IsNullOrWhiteSpace(o.ApiKey)) throw new ModeloMoviException("Movi no tiene clave configurada.");

        var parametros = ArmarParametros(o, instrucciones, conversacion, herramientas);
        using var tiempo = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        tiempo.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, o.TiempoMaximoSegundos)));
        try
        {
            var respuesta = await Cliente(o).Messages.Create(parametros, tiempo.Token);
            return LeerRespuesta(respuesta);
        }
        // Sin el cuerpo de los errores: puede repetir partes de la conversación.
        catch (AnthropicUnauthorizedException ex)
        {
            _log.LogError("Claude rechazó la clave de Movi (401). Revise el secreto claude_api_key.");
            throw new ModeloMoviException("Claude rechazó la clave.", ex);
        }
        catch (AnthropicRateLimitException ex)
        {
            _log.LogWarning("Claude respondió 429: límite de la cuenta.");
            throw new ModeloMoviException("Claude está ocupado.", ex);
        }
        catch (AnthropicException ex)
        {
            _log.LogWarning("Claude no respondió ({Tipo}).", ex.GetType().Name);
            throw new ModeloMoviException("Claude no respondió.", ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new ModeloMoviException("Claude no respondió a tiempo.", ex);
        }
    }

    private AnthropicClient Cliente(ClaudeOptions o)
    {
        lock (_candado)
        {
            if (_cliente is { } c && c.Clave == o.ApiKey && c.Segundos == o.TiempoMaximoSegundos) return c.Cliente;
            var nuevo = new AnthropicClient
            {
                ApiKey = o.ApiKey!,
                Timeout = TimeSpan.FromSeconds(Math.Max(5, o.TiempoMaximoSegundos)),
                MaxRetries = 1,
            };
            _cliente = (o.ApiKey!, o.TiempoMaximoSegundos, nuevo);
            return nuevo;
        }
    }

    public static MessageCreateParams ArmarParametros(ClaudeOptions o, string instrucciones,
        IReadOnlyList<ParteConversacion> conversacion, IReadOnlyList<DeclaracionHerramienta> herramientas)
    {
        return new MessageCreateParams
        {
            Model = o.Modelo,
            MaxTokens = Math.Clamp(o.MaximoTokensRespuesta, 256, 4096),
            // Sin razonamiento extendido: Movi consulta y arma tarjetas, no necesita pensar largo.
            Thinking = new ThinkingConfigDisabled(),
            OutputConfig = new OutputConfig { Effort = Esfuerzo(o.Esfuerzo) },
            // Las instrucciones y las herramientas se repiten en cada pregunta; con caché cuestan ~10 %.
            System = new List<TextBlockParam> { new() { Text = instrucciones, CacheControl = new CacheControlEphemeral() } },
            // Caché automática al final: las rondas de herramientas de una misma pregunta reusan lo anterior.
            CacheControl = new CacheControlEphemeral(),
            Tools = herramientas.Select(h => (ToolUnion)Herramienta(h)).ToList(),
            Messages = Mensajes(conversacion),
        };
    }

    private static Effort Esfuerzo(string? valor) => valor?.Trim().ToLowerInvariant() switch
    {
        "medium" => Effort.Medium,
        "high" => Effort.High,
        _ => Effort.Low, // xhigh y max no se admiten sin razonamiento extendido
    };

    private static Tool Herramienta(DeclaracionHerramienta h)
    {
        var propiedades = h.Parametros["properties"] is JsonObject p
            ? JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(p.ToJsonString())!
            : new Dictionary<string, JsonElement>();
        var obligatorios = (h.Parametros["required"] as JsonArray)?.Select(n => n!.GetValue<string>()).ToList() ?? [];
        return new Tool
        {
            Name = h.Nombre,
            Description = h.Descripcion,
            InputSchema = new() { Properties = propiedades, Required = obligatorios },
        };
    }

    /// <summary>
    /// Agrupa las partes por rol (los resultados de herramientas van del lado de la persona, como tool_result)
    /// y empareja cada resultado con su llamada por el id. Si el historial empieza con Movi, eso se omite:
    /// la conversación con Claude debe empezar por la persona.
    /// </summary>
    private static List<MessageParam> Mensajes(IReadOnlyList<ParteConversacion> conversacion)
    {
        var mensajes = new List<MessageParam>();
        var pendientes = new Queue<string>();
        var numero = 0;
        string? rol = null;
        List<ContentBlockParam>? bloques = null;

        void Cerrar()
        {
            if (bloques is null || rol is null) return;
            mensajes.Add(rol == "user" ? new UserMessageParam { Content = bloques } : new AssistantMessageParam { Content = bloques });
        }

        foreach (var parte in conversacion)
        {
            string r;
            ContentBlockParam bloque;
            switch (parte)
            {
                case TextoUsuario t:
                    (r, bloque) = ("user", new TextBlockParam { Text = t.Texto });
                    break;
                case TextoModelo t:
                    (r, bloque) = ("assistant", new TextBlockParam { Text = t.Texto });
                    break;
                case LlamadaHerramienta l:
                    var id = l.Id ?? $"movi_{++numero}";
                    pendientes.Enqueue(id);
                    (r, bloque) = ("assistant", new ToolUseBlockParam
                    {
                        ID = id,
                        Name = l.Nombre,
                        Input = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(l.Argumentos.ToJsonString())!,
                    });
                    break;
                case ResultadoHerramienta res:
                    var idResultado = res.Id ?? (pendientes.Count > 0 ? pendientes.Dequeue() : $"movi_{++numero}");
                    (r, bloque) = ("user", new ToolResultBlockParam { ToolUseID = idResultado, Content = res.Resultado.ToJsonString() });
                    break;
                default:
                    throw new InvalidOperationException("Parte de conversación desconocida.");
            }
            if (mensajes.Count == 0 && bloques is null && r == "assistant") continue;
            if (r != rol)
            {
                Cerrar();
                bloques = [];
                rol = r;
            }
            bloques!.Add(bloque);
        }
        Cerrar();
        return mensajes;
    }

    public const string TextoRechazo =
        "No puedo ayudar con eso. Pregúnteme por los viajes, los conductores, los soportes, los pagos o el NIT de una empresa.";

    public const string TextoMuyLargo = "La respuesta quedó demasiado larga. Pregúnteme algo más concreto.";

    public static RespuestaModelo LeerRespuesta(Message respuesta)
    {
        var u = respuesta.Usage;
        var uso = new UsoTokens(u.InputTokens, u.OutputTokens, u.CacheReadInputTokens ?? 0, u.CacheCreationInputTokens ?? 0);

        if (respuesta.StopReason == "refusal") return new RespuestaModelo(TextoRechazo, [], uso);

        var textos = new List<string>();
        var llamadas = new List<LlamadaHerramienta>();
        foreach (var bloque in respuesta.Content)
        {
            if (bloque.TryPickText(out TextBlock? texto)) textos.Add(texto.Text);
            else if (bloque.TryPickToolUse(out ToolUseBlock? llamada))
            {
                var argumentos = JsonSerializer.SerializeToNode(llamada.Input) as JsonObject ?? new JsonObject();
                llamadas.Add(new LlamadaHerramienta(llamada.Name, argumentos, Id: llamada.ID));
            }
        }
        var unido = string.Join("", textos).Trim();

        // Cortada por el tope de tokens: una llamada a medias no se ejecuta.
        if (respuesta.StopReason == "max_tokens")
            return new RespuestaModelo(unido.Length == 0 ? TextoMuyLargo : unido, [], uso);

        return new RespuestaModelo(unido.Length == 0 ? null : unido, llamadas, uso);
    }
}
