using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;

namespace LogisticaBackend.Middleware;

/// <summary>
/// PostgreSQL no admite U+0000 en un texto: un NUL en el cuerpo o en la consulta llegaba hasta la base y
/// respondía 500 al guardar y 503 en los filtros, incluso en el login sin sesión (H18). Aquí se corta antes.
/// </summary>
public sealed class TextoSinNulConverter : JsonConverter<string>
{
    public override bool HandleNull => false;

    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var texto = reader.GetString();
        if (texto is not null && texto.Contains('\0'))
        {
            throw new JsonException("El texto contiene un carácter no permitido.");
        }
        return texto;
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}

public static class SinCaracterNul
{
    /// <summary>Rechaza con 400 una ruta o una consulta que traiga un NUL (%00).</summary>
    public static IApplicationBuilder UseSinCaracterNul(this IApplicationBuilder app) => app.Use(async (http, siguiente) =>
    {
        var consulta = http.Request.QueryString.Value ?? string.Empty;
        var ruta = http.Request.Path.Value ?? string.Empty;
        if (consulta.Contains("%00", StringComparison.Ordinal) || consulta.Contains('\0') || ruta.Contains('\0'))
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            await http.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
            {
                HttpContext = http,
                ProblemDetails = new ProblemDetails
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = "Solicitud rechazada",
                    Detail = "La dirección contiene un carácter no permitido.",
                },
            });
            return;
        }
        await siguiente();
    });
}
