using System.Net;
using System.Net.Http.Headers;
using Azure.Core;
using Microsoft.Extensions.Http.Resilience;
using Polly;
using Polly.Timeout;

namespace LogisticaBackend.SharePoint;

/// <summary>
/// Reintentos y tiempos límite de las llamadas a Graph y a la REST de SharePoint.
/// - 429 y 503: siempre se reintenta, respetando Retry-After (el servicio no procesó la petición).
/// - Otros 5xx, 408, errores de red y tiempo límite: solo en métodos que no crean nada (todo menos
///   POST), para no duplicar una placa si la primera petición sí llegó.
/// - Espera exponencial con variación aleatoria, tiempo límite por intento y total.
/// </summary>
public static class ResilienciaSharePoint
{
    public static void Configurar(ResiliencePipelineBuilder<HttpResponseMessage> builder, ResilienciaSharePointOptions o)
    {
        builder.AddTimeout(o.TiempoLimiteTotal);
        builder.AddRetry(new HttpRetryStrategyOptions
        {
            MaxRetryAttempts = Math.Max(o.MaxReintentos, 0),
            BackoffType = DelayBackoffType.Exponential,
            UseJitter = true,
            Delay = o.EsperaBase,
            ShouldRetryAfterHeader = true,
            ShouldHandle = args => ValueTask.FromResult(DebeReintentar(args.Outcome, args.Context.GetRequestMessage()?.Method)),
        });
        builder.AddTimeout(o.TiempoLimiteIntento);
    }

    public static bool DebeReintentar(Outcome<HttpResponseMessage> resultado, HttpMethod? metodo)
    {
        var codigo = resultado.Result?.StatusCode;
        if (codigo is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable) return true;

        if (metodo == HttpMethod.Post) return false;

        return resultado.Exception is HttpRequestException or TimeoutRejectedException
            || codigo is HttpStatusCode.RequestTimeout
            || (codigo is { } c && (int)c >= 500);
    }
}

/// <summary>
/// Agrega el token de aplicación (certificado) a las llamadas a la REST de SharePoint. El token se
/// pide para https://{tenant}.sharepoint.com/.default; Azure.Identity lo guarda en caché.
/// </summary>
public sealed class TokenSharePointHandler(TokenCredential credencial, string audiencia) : DelegatingHandler
{
    private readonly string[] _alcances = [$"{audiencia.TrimEnd('/')}/.default"];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // Nunca se envía el token a un host distinto del sitio (por ejemplo, por una redirección).
        if (request.RequestUri is null || !request.RequestUri.GetLeftPart(UriPartial.Authority).Equals(audiencia.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Petición a un host distinto del sitio de SharePoint.");
        }

        var token = await credencial.GetTokenAsync(new TokenRequestContext(_alcances), cancellationToken);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        return await base.SendAsync(request, cancellationToken);
    }
}
