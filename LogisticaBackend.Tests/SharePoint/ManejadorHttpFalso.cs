using System.Net;
using System.Text;
using Azure.Core;

namespace LogisticaBackend.Tests.SharePoint;

/// <summary>HttpMessageHandler que responde lo que la prueba programa y guarda cada petición. No usa la red.</summary>
public sealed class ManejadorHttpFalso(Func<HttpRequestMessage, int, Task<HttpResponseMessage>> responder) : HttpMessageHandler
{
    public List<(HttpMethod Metodo, Uri Uri, string? Cuerpo, string? Autorizacion)> Peticiones { get; } = [];

    public ManejadorHttpFalso(params Func<HttpResponseMessage>[] respuestas)
        : this((_, n) => Task.FromResult(respuestas[Math.Min(n, respuestas.Length - 1)]()))
    {
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var cuerpo = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        Peticiones.Add((request.Method, request.RequestUri!, cuerpo, request.Headers.Authorization?.ToString()));
        // WaitAsync: el tiempo límite de Polly cancela el token y el manejador debe soltar la espera.
        var respuesta = await responder(request, Peticiones.Count - 1).WaitAsync(cancellationToken);
        respuesta.RequestMessage = request;
        return respuesta;
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode codigo = HttpStatusCode.OK) =>
        new(codigo) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Codigo(HttpStatusCode codigo, TimeSpan? reintentarEn = null)
    {
        var r = new HttpResponseMessage(codigo)
        {
            Content = new StringContent("""{"error":{"code":"x","message":"x"}}""", Encoding.UTF8, "application/json"),
        };
        if (reintentarEn is { } t) r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(t);
        return r;
    }
}

/// <summary>Credencial que entrega un token fijo sin contactar a Entra.</summary>
public sealed class CredencialFalsa : TokenCredential
{
    public List<string[]> AlcancesPedidos { get; } = [];

    public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
    {
        AlcancesPedidos.Add(requestContext.Scopes);
        return new AccessToken("token-falso", DateTimeOffset.UtcNow.AddHours(1));
    }

    public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
        ValueTask.FromResult(GetToken(requestContext, cancellationToken));
}
