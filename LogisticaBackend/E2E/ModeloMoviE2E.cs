using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LogisticaBackend.Services.Movi;

namespace LogisticaBackend.E2E;

/// <summary>
/// Modelo de Movi para el entorno E2E: sin red ni clave. Entiende dos frases fijas ("¿cómo va el viaje de
/// la placa ABC123?" y "Crea un viaje: conductor C001, placa ABC123, de X a Y, cliente Z, flete N") y
/// redacta la respuesta a partir del resultado de la herramienta, como haría el modelo real.
/// </summary>
public sealed partial class ModeloMoviE2E : IModeloMovi
{
    public bool Disponible => true;

    public Task<RespuestaModelo> GenerarAsync(string instrucciones, IReadOnlyList<ParteConversacion> conversacion,
        IReadOnlyList<DeclaracionHerramienta> herramientas, CancellationToken cancellationToken) =>
        Task.FromResult(conversacion[^1] switch
        {
            ResultadoHerramienta r => new RespuestaModelo(Redactar(r), []),
            TextoUsuario u => Interpretar(u.Texto),
            _ => new RespuestaModelo("¿En qué le ayudo?", []),
        });

    private static RespuestaModelo Interpretar(string texto)
    {
        if (CrearViaje().Match(texto) is { Success: true } m)
        {
            var args = new JsonObject
            {
                ["conductorCodigo"] = m.Groups["conductor"].Value.Trim(),
                ["placa"] = m.Groups["placa"].Value.Trim(),
                ["origen"] = m.Groups["origen"].Value.Trim(),
                ["destino"] = m.Groups["destino"].Value.Trim(),
                ["cliente"] = m.Groups["cliente"].Value.Trim(),
                ["flete"] = decimal.Parse(m.Groups["flete"].Value.Replace(".", ""), CultureInfo.InvariantCulture),
            };
            return new RespuestaModelo(null, [new LlamadaHerramienta("preparar_crear_viaje", args)]);
        }
        if (PlacaEnTexto().Match(texto) is { Success: true } p)
        {
            return new RespuestaModelo(null, [new LlamadaHerramienta("buscar_viajes", new JsonObject { ["placa"] = p.Groups[1].Value.ToUpperInvariant() })]);
        }
        return new RespuestaModelo("Puedo consultar viajes por placa o preparar un viaje nuevo.", []);
    }

    private static string Redactar(ResultadoHerramienta r)
    {
        if (r.Resultado["error"]?.GetValue<string>() is { } error) return "No pude hacerlo: " + error;
        if (r.Nombre.StartsWith("preparar_", StringComparison.Ordinal))
        {
            return "Preparé la propuesta. Revísela y pulse Confirmar si está de acuerdo.";
        }
        if (r.Nombre == "buscar_viajes")
        {
            var viajes = r.Resultado["datos"]?["viajes"]?.AsArray() ?? [];
            if (viajes.Count == 0) return "No encontré viajes con esos datos.";
            var v = viajes[0]!;
            return $"El viaje #{v["id"]} de la placa {v["placa"]} va de {v["origen"]} a {v["destino"]} y está en estado {v["estado"]}.";
        }
        return "Listo.";
    }

    [GeneratedRegex(@"crea\w*\s+un\s+viaje\W+conductor\s+(?<conductor>[^,]+),\s*placa\s+(?<placa>[^,]+),\s*de\s+(?<origen>.+?)\s+a\s+(?<destino>[^,]+),\s*cliente\s+(?<cliente>[^,]+),\s*flete\s+(?<flete>[\d.]+)",
        RegexOptions.IgnoreCase)]
    private static partial Regex CrearViaje();

    [GeneratedRegex(@"placa\s+([A-Za-z]{3}\d{3})", RegexOptions.IgnoreCase)]
    private static partial Regex PlacaEnTexto();
}
