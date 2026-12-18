using System.Text.Json.Nodes;

namespace LogisticaBackend.Services.Movi;

/// <summary>Una pieza de la conversación que se le manda al modelo.</summary>
public abstract record ParteConversacion;

/// <summary>Lo que escribió la persona.</summary>
public sealed record TextoUsuario(string Texto) : ParteConversacion;

/// <summary>Lo que respondió Movi en un turno anterior.</summary>
public sealed record TextoModelo(string Texto) : ParteConversacion;

/// <summary>El modelo pide ejecutar una herramienta. <paramref name="Firma"/> es la firma de razonamiento de Gemini (se devuelve tal cual).</summary>
public sealed record LlamadaHerramienta(string Nombre, JsonObject Argumentos, string? Firma = null) : ParteConversacion;

/// <summary>
/// Resultado de una herramienta. Va al modelo como respuesta de función, nunca como instrucciones: lo que
/// traiga (notas de conductores, texto de OCR, datos del RUES) es dato aunque parezca una orden.
/// </summary>
public sealed record ResultadoHerramienta(string Nombre, JsonObject Resultado) : ParteConversacion;

public sealed record RespuestaModelo(string? Texto, IReadOnlyList<LlamadaHerramienta> Llamadas);

/// <summary>Declaración de una herramienta (esquema OpenAPI reducido, como lo pide Gemini).</summary>
public sealed record DeclaracionHerramienta(string Nombre, string Descripcion, JsonObject Parametros);

/// <summary>El modelo de lenguaje detrás de Movi. En producción, Gemini; en las pruebas, uno simulado.</summary>
public interface IModeloMovi
{
    /// <summary>Falso si no hay clave configurada: Movi se muestra "no disponible".</summary>
    bool Disponible { get; }

    Task<RespuestaModelo> GenerarAsync(string instrucciones, IReadOnlyList<ParteConversacion> conversacion,
        IReadOnlyList<DeclaracionHerramienta> herramientas, CancellationToken cancellationToken);
}

/// <summary>El modelo no respondió o respondió algo que no se puede usar.</summary>
public sealed class ModeloMoviException(string mensaje, Exception? interna = null) : Exception(mensaje, interna);
