using System.Text.Json.Nodes;

namespace LogisticaBackend.Services.Movi;

/// <summary>Una pieza de la conversación que se le manda al modelo.</summary>
public abstract record ParteConversacion;

/// <summary>Lo que escribió la persona.</summary>
public sealed record TextoUsuario(string Texto) : ParteConversacion;

/// <summary>Lo que respondió Movi en un turno anterior.</summary>
public sealed record TextoModelo(string Texto) : ParteConversacion;

/// <summary>
/// El modelo pide ejecutar una herramienta. <paramref name="Firma"/> es la firma de razonamiento de Gemini y
/// <paramref name="Id"/> el identificador de la llamada en Claude: se devuelven tal cual.
/// </summary>
public sealed record LlamadaHerramienta(string Nombre, JsonObject Argumentos, string? Firma = null, string? Id = null) : ParteConversacion;

/// <summary>
/// Resultado de una herramienta. Va al modelo como respuesta de función, nunca como instrucciones: lo que
/// traiga (notas de conductores, texto de OCR, datos del RUES) es dato aunque parezca una orden.
/// </summary>
public sealed record ResultadoHerramienta(string Nombre, JsonObject Resultado, string? Id = null) : ParteConversacion;

/// <summary>Tokens que gastó una llamada al modelo (para el registro de consumo).</summary>
public sealed record UsoTokens(long Entrada, long Salida, long CacheLeida = 0, long CacheEscrita = 0)
{
    public static UsoTokens operator +(UsoTokens a, UsoTokens b) =>
        new(a.Entrada + b.Entrada, a.Salida + b.Salida, a.CacheLeida + b.CacheLeida, a.CacheEscrita + b.CacheEscrita);
}

public sealed record RespuestaModelo(string? Texto, IReadOnlyList<LlamadaHerramienta> Llamadas, UsoTokens? Uso = null);

/// <summary>Declaración de una herramienta: <paramref name="Parametros"/> es un JSON Schema de tipo objeto.</summary>
public sealed record DeclaracionHerramienta(string Nombre, string Descripcion, JsonObject Parametros);

/// <summary>El modelo de lenguaje detrás de Movi: Claude (por defecto) o Gemini; en las pruebas, uno simulado.</summary>
public interface IModeloMovi
{
    /// <summary>Falso si no hay clave configurada: Movi se muestra "no disponible".</summary>
    bool Disponible { get; }

    Task<RespuestaModelo> GenerarAsync(string instrucciones, IReadOnlyList<ParteConversacion> conversacion,
        IReadOnlyList<DeclaracionHerramienta> herramientas, CancellationToken cancellationToken);
}

/// <summary>El modelo no respondió o respondió algo que no se puede usar.</summary>
public sealed class ModeloMoviException(string mensaje, Exception? interna = null) : Exception(mensaje, interna);
