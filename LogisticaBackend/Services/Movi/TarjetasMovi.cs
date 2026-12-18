using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.Caching.Memory;

namespace LogisticaBackend.Services.Movi;

/// <summary>
/// Acción que Movi propone y la persona confirma. Movi nunca la ejecuta: el panel la manda, al confirmar,
/// al mismo endpoint y con las mismas validaciones que la pantalla normal.
/// </summary>
public sealed record TarjetaMovi(
    Guid Id, string Titulo, IReadOnlyList<string> Detalle, string Metodo, string Ruta, JsonElement Cuerpo, bool Idempotente);

/// <summary>Tarjetas emitidas, por persona, con vencimiento. Solo sirven para marcar la acción "con ayuda de Movi".</summary>
public sealed class AlmacenTarjetasMovi
{
    private readonly IMemoryCache _cache;

    public AlmacenTarjetasMovi(IMemoryCache cache) => _cache = cache;

    private sealed record Emitida(string UsuarioId, string Metodo, string Ruta);

    public void Guardar(TarjetaMovi tarjeta, string usuarioId) =>
        _cache.Set(Clave(tarjeta.Id), new Emitida(usuarioId, tarjeta.Metodo, tarjeta.Ruta), LimitesMovi.VigenciaTarjeta);

    /// <summary>La tarjeta existe, es de esta persona y corresponde a esta petición.</summary>
    public bool Corresponde(Guid id, string? usuarioId, string metodo, string ruta) =>
        usuarioId is not null && _cache.TryGetValue(Clave(id), out Emitida? e) && e is not null &&
        e.UsuarioId == usuarioId &&
        string.Equals(e.Metodo, metodo, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(e.Ruta.TrimEnd('/'), ruta.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    public void Usada(Guid id) => _cache.Remove(Clave(id));

    private static string Clave(Guid id) => "movi-tarjeta:" + id;
}

/// <summary>
/// Una petición con el encabezado X-Movi-Tarjeta es la confirmación de una tarjeta de Movi. Si la tarjeta
/// corresponde, la auditoría de esa acción la anota "con ayuda de Movi"; si no (vencida, de otra persona u
/// otra ruta), se rechaza sin ejecutar nada.
/// </summary>
public static class MarcaMovi
{
    public const string Encabezado = "X-Movi-Tarjeta";
    public const string ClaveItem = "logistica.conAyudaDeMovi";

    public static bool ConAyudaDeMovi(this HttpContext? http) => http?.Items[ClaveItem] is true;

    public static IApplicationBuilder UseMarcaMovi(this IApplicationBuilder app) => app.Use(async (http, siguiente) =>
    {
        if (!http.Request.Headers.TryGetValue(Encabezado, out var valor))
        {
            await siguiente(http);
            return;
        }

        var almacen = http.RequestServices.GetRequiredService<AlmacenTarjetasMovi>();
        var usuario = http.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(valor.ToString(), out var id) ||
            !almacen.Corresponde(id, usuario, http.Request.Method, http.Request.Path.Value ?? ""))
        {
            var problemas = http.RequestServices.GetRequiredService<ProblemDetailsFactory>();
            var problema = problemas.CreateProblemDetails(http, StatusCodes.Status409Conflict, "La propuesta de Movi ya no es válida",
                detail: "Venció, ya se usó o no corresponde a esta acción. Pídale a Movi que la prepare de nuevo.");
            http.Response.StatusCode = StatusCodes.Status409Conflict;
            await http.Response.WriteAsJsonAsync(problema, (JsonSerializerOptions?)null, "application/problem+json");
            return;
        }

        http.Items[ClaveItem] = true;
        await siguiente(http);
        if (http.Response.StatusCode is >= 200 and < 300) almacen.Usada(id);
    });
}
