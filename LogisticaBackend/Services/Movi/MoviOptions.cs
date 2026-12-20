namespace LogisticaBackend.Services.Movi;

/// <summary>Sección "Movi": qué modelo usa y cuánto se puede usar por día.</summary>
public sealed class MoviOptions
{
    public const string SectionName = "Movi";

    /// <summary>"claude" (por defecto) o "gemini".</summary>
    public string Proveedor { get; set; } = "claude";

    /// <summary>Preguntas por persona en un día (hora de Colombia). 0 = sin cupo.</summary>
    public int CupoDiarioPorUsuario { get; set; } = 50;

    /// <summary>Preguntas de todo el panel en un día. 0 = sin cupo.</summary>
    public int CupoDiarioTotal { get; set; } = 500;
}

/// <summary>
/// Sección "Claude". La clave va en user-secrets (desarrollo) o en el secreto de Docker claude_api_key
/// (producción); nunca en el frontend ni en el repositorio. Sin clave, Movi queda "no disponible".
/// </summary>
public sealed class ClaudeOptions
{
    public const string SectionName = "Claude";

    public string? ApiKey { get; set; }

    /// <summary>Haiku 5.5: el más económico, suficiente para consultar y preparar tarjetas.</summary>
    public string Modelo { get; set; } = "claude-haiku-5-5";

    /// <summary>Tope de tokens de cada respuesta: Movi contesta corto.</summary>
    public int MaximoTokensRespuesta { get; set; } = 1024;

    /// <summary>low, medium o high. Bajo gasta menos y alcanza para estas tareas.</summary>
    public string Esfuerzo { get; set; } = "low";

    public int TiempoMaximoSegundos { get; set; } = 30;
}

/// <summary>
/// Sección "Gemini". La clave va en user-secrets (desarrollo) o en el secreto de Docker gemini_api_key
/// (producción); nunca en el frontend ni en el repositorio. Sin clave, Movi queda "no disponible".
/// </summary>
public sealed class GeminiOptions
{
    public const string SectionName = "Gemini";

    public string? ApiKey { get; set; }

    public string Modelo { get; set; } = "gemini-3.5-flash";

    public string Endpoint { get; set; } = "https://generativelanguage.googleapis.com/";

    public int TiempoMaximoSegundos { get; set; } = 30;
}

/// <summary>Límites de la conversación con Movi.</summary>
public static class LimitesMovi
{
    public const int MaximoCaracteresMensaje = 1000;
    public const int MaximoMensajes = 20;
    public const int MaximoRondasHerramientas = 5;
    public const int MaximoLlamadasPorRonda = 4;
    public static readonly TimeSpan VigenciaTarjeta = TimeSpan.FromMinutes(15);
}
