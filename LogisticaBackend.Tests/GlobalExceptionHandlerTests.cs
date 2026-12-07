using System.Text.Json;
using Azure;
using LogisticaBackend.Middleware;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.AspNetCore.Http.Features;
using Shouldly;

namespace LogisticaBackend.Tests;

public class GlobalExceptionHandlerTests
{
    private static async Task<(int Status, string Cuerpo)> ManejarAsync(Exception ex,
        Microsoft.Extensions.Logging.ILogger<GlobalExceptionHandler>? logger = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddProblemDetailsLogistica();
        var sp = services.BuildServiceProvider();

        var http = new DefaultHttpContext { RequestServices = sp };
        http.Request.Path = "/api/planillas/123";
        var cuerpo = new MemoryStream();
        http.Response.Body = cuerpo;

        var handler = new GlobalExceptionHandler(sp.GetRequiredService<IProblemDetailsService>(), logger ?? NullLogger<GlobalExceptionHandler>.Instance);
        (await handler.TryHandleAsync(http, ex, CancellationToken.None)).ShouldBeTrue();

        return (http.Response.StatusCode, System.Text.Encoding.UTF8.GetString(cuerpo.ToArray()));
    }

    [Fact]
    public async Task ErrorInesperado_NoExponeMensajeNiStackTrace()
    {
        var (status, cuerpo) = await ManejarAsync(new InvalidOperationException("Password=secreto123 en tabla usuarios"));

        status.ShouldBe(500);
        cuerpo.ShouldNotContain("secreto123");
        cuerpo.ShouldNotContain("InvalidOperationException");
        cuerpo.ShouldNotContain("at LogisticaBackend");

        using var json = JsonDocument.Parse(cuerpo);
        json.RootElement.GetProperty("title").GetString().ShouldBe("Error interno");
        json.RootElement.GetProperty("traceId").GetString().ShouldNotBeNullOrWhiteSpace();
        json.RootElement.TryGetProperty("instance", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task ErrorDeAzure_Devuelve502Generico()
    {
        var (status, cuerpo) = await ManejarAsync(new RequestFailedException(401, "Access denied due to invalid subscription key", "401", null));

        status.ShouldBe(502);
        cuerpo.ShouldNotContain("subscription key");
    }

    [Fact]
    public async Task ConflictoDeConcurrencia_Devuelve409()
    {
        var (status, cuerpo) = await ManejarAsync(new Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException("expected 1 row(s) but affected 0"));

        status.ShouldBe(409);
        cuerpo.ShouldNotContain("affected 0");
        using var json = JsonDocument.Parse(cuerpo);
        json.RootElement.GetProperty("detail").GetString()
            .ShouldBe("El registro fue modificado por otra persona. Recarga e intenta de nuevo.");
    }

    [Fact]
    public async Task SolicitudHttpInvalida_NoExponeMensajeInterno()
    {
        var (status, cuerpo) = await ManejarAsync(new BadHttpRequestException("Unexpected end of request content.", 400));

        status.ShouldBe(400);
        cuerpo.ShouldNotContain("Unexpected end");
    }

    [Fact]
    public async Task ViolacionDeCheck_Devuelve422GenericoSinNombresInternos()
    {
        // H04: red de seguridad. Lo que se escape a las validaciones y choque con un CHECK es un 422, no un 500.
        var pg = new Npgsql.PostgresException("new row for relation \"viajes\" violates check constraint \"ck_viajes_fechas_en_orden\"",
            "ERROR", "ERROR", Npgsql.PostgresErrorCodes.CheckViolation, tableName: "viajes", constraintName: "ck_viajes_fechas_en_orden");
        var logger = new LoggerDePrueba();
        var (status, cuerpo) = await ManejarAsync(new Microsoft.EntityFrameworkCore.DbUpdateException("An error occurred while saving", pg), logger);

        status.ShouldBe(422);
        cuerpo.ShouldNotContain("ck_viajes");
        cuerpo.ShouldNotContain("viajes");
        using var json = JsonDocument.Parse(cuerpo);
        json.RootElement.GetProperty("detail").GetString()
            .ShouldBe("Los datos no cumplen una regla del sistema. Revisa las fechas y los valores.");
        // El error completo queda en el registro.
        var registro = logger.Entradas.ShouldHaveSingleItem();
        registro.Nivel.ShouldBe(Microsoft.Extensions.Logging.LogLevel.Error);
        registro.Excepcion.ShouldNotBeNull().InnerException.ShouldBeSameAs(pg);
    }

    [Fact]
    public async Task ViolacionDeCheckSinEnvolver_TambienDevuelve422()
    {
        var pg = new Npgsql.PostgresException("violates check constraint", "ERROR", "ERROR", Npgsql.PostgresErrorCodes.CheckViolation);
        (await ManejarAsync(pg)).Status.ShouldBe(422);
    }

    private sealed class LoggerDePrueba : Microsoft.Extensions.Logging.ILogger<GlobalExceptionHandler>
    {
        public List<(Microsoft.Extensions.Logging.LogLevel Nivel, Exception? Excepcion)> Entradas { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter) => Entradas.Add((logLevel, exception));
    }
}
