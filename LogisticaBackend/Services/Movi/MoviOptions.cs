namespace LogisticaBackend.Services.Movi;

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
