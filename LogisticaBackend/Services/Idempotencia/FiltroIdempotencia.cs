using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using LogisticaBackend.Data;
using LogisticaBackend.Data.Configurations;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Middleware;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LogisticaBackend.Services.Idempotencia;

/// <summary>
/// Marca una acción que exige el encabezado <c>Idempotency-Key</c> (H39): traslados, pagos, ajustes,
/// saldo inicial y justificaciones.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class IdempotenteAttribute : Attribute, IFilterFactory
{
    public bool IsReusable => false;

    public IFilterMetadata CreateInstance(IServiceProvider serviceProvider) => serviceProvider.GetRequiredService<FiltroIdempotencia>();
}

/// <summary>
/// H39: un mismo envío no repite la operación. El frontend manda un UUID por envío de formulario
/// (el mismo si reintenta). Este filtro abre la transacción de la operación e inserta primero la clave
/// (usuario, clave, ruta, hash del cuerpo) con índice único; la operación usa esa misma transacción.
/// Si sale bien, guarda su respuesta en la fila y confirma todo junto; si falla, no queda nada y el
/// reintento la vuelve a hacer.
/// <list type="bullet">
/// <item>Misma clave y mismo cuerpo: la respuesta guardada, sin repetir la operación. Si el primer
/// envío sigue en curso, el segundo espera en el índice único y después recibe esa respuesta.</item>
/// <item>Misma clave con otro cuerpo u otra ruta: 422.</item>
/// <item>Sin el encabezado, o si no es un UUID: 400.</item>
/// </list>
/// La clave es lo primero que se inserta: es una fila propia, sin relación con el conductor ni el
/// viaje, y solo choca con otro envío de la misma clave (ver docs/bloqueos.md).
/// </summary>
public sealed class FiltroIdempotencia(AppDbContext db, TimeProvider reloj, IOptions<JsonOptions> json) : IAsyncResourceFilter
{
    public const string Encabezado = "Idempotency-Key";
    public const string EncabezadoRepetido = "Idempotency-Replayed";
    public static readonly TimeSpan Vigencia = TimeSpan.FromDays(7);

    public const string MensajeSinClave = "Esta operación exige el encabezado Idempotency-Key con un UUID nuevo por cada envío.";
    public const string MensajeOtroCuerpo =
        "Este envío ya se registró con otros datos. Cierra el formulario y vuelve a abrirlo para registrar uno nuevo.";

    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        var http = context.HttpContext;
        if (!http.Request.Headers.TryGetValue(Encabezado, out var valor) || !Guid.TryParse(valor.ToString(), out var clave))
        {
            context.Result = Problemas.Crear(http, StatusCodes.Status400BadRequest, "Falta la clave del envío", MensajeSinClave);
            return;
        }
        if (!Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var usuarioId))
        {
            context.Result = Problemas.Crear(http, StatusCodes.Status401Unauthorized, "Sin sesión", "Inicia sesión de nuevo.");
            return;
        }

        var ruta = $"{http.Request.Method} {http.Request.Path}";
        var hash = await HashCuerpoAsync(http.Request);
        var ahora = reloj.GetUtcNow().UtcDateTime;
        var ct = http.RequestAborted;

        // Ya registrado (lo normal en un reintento): la respuesta guardada, sin transacción.
        if (await GuardadaAsync(usuarioId, clave, ahora, ct) is { } guardada)
        {
            context.Result = Responder(http, guardada, ruta, hash);
            return;
        }

        await using var transaccion = await db.Database.BeginTransactionAsync(ct);
        // Una vencida que la limpieza diaria todavía no borró no cuenta.
        await db.ClavesIdempotencia.Where(c => c.UsuarioId == usuarioId && c.Clave == clave && c.CreadaEn < ahora - Vigencia).ExecuteDeleteAsync(ct);
        var fila = new ClaveIdempotencia { UsuarioId = usuarioId, Clave = clave, Ruta = ruta, HashCuerpo = hash, CreadaEn = ahora };
        db.ClavesIdempotencia.Add(fila);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException
            { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation, ConstraintName: ClaveIdempotenciaConfiguration.ClaveUnica })
        {
            // El mismo envío llegó a la vez y ya se confirmó: se esperó en el índice único.
            await transaccion.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            var otra = await GuardadaAsync(usuarioId, clave, ahora, CancellationToken.None)
                ?? throw new InvalidOperationException("La clave de idempotencia chocó pero no se encontró.");
            context.Result = Responder(http, otra, ruta, hash);
            return;
        }

        var ejecutado = await next();
        if (ejecutado.Exception is not null && !ejecutado.ExceptionHandled) return; // se revierte al salir
        if (ejecutado.Result is not ObjectResult { } resultado || (resultado.StatusCode ?? StatusCodes.Status200OK) is < 200 or >= 300) return;

        fila.Estado = resultado.StatusCode ?? StatusCodes.Status200OK;
        fila.Respuesta = JsonSerializer.Serialize(resultado.Value, resultado.Value?.GetType() ?? typeof(object), json.Value.JsonSerializerOptions);
        await db.SaveChangesAsync(CancellationToken.None);
        await transaccion.CommitAsync(CancellationToken.None);
    }

    private Task<ClaveIdempotencia?> GuardadaAsync(Guid usuarioId, Guid clave, DateTime ahora, CancellationToken ct) =>
        db.ClavesIdempotencia.AsNoTracking()
            .FirstOrDefaultAsync(c => c.UsuarioId == usuarioId && c.Clave == clave && c.CreadaEn >= ahora - Vigencia, ct);

    private static IActionResult Responder(HttpContext http, ClaveIdempotencia guardada, string ruta, string hash)
    {
        if (guardada.Ruta != ruta || guardada.HashCuerpo != hash)
        {
            return Problemas.Crear(http, StatusCodes.Status422UnprocessableEntity, "Clave del envío ya usada", MensajeOtroCuerpo);
        }
        http.Response.Headers[EncabezadoRepetido] = "true";
        return new ContentResult { StatusCode = guardada.Estado, Content = guardada.Respuesta, ContentType = "application/json; charset=utf-8" };
    }

    private static async Task<string> HashCuerpoAsync(HttpRequest request)
    {
        // Multipart (carga de soportes): el navegador cambia el separador en cada envío, así que el mismo
        // formulario reenviado daría otro hash. Se resume lo que trae: los campos y el SHA-256 de cada archivo.
        if (request.HasFormContentType && request.ContentType?.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase) == true)
        {
            var form = await request.ReadFormAsync(request.HttpContext.RequestAborted);
            using var resumen = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var clave in form.Keys.Order(StringComparer.Ordinal))
            {
                resumen.AppendData(System.Text.Encoding.UTF8.GetBytes($"c:{clave}={string.Join('\u001f', form[clave].ToArray())}\u001e"));
            }
            foreach (var archivo in form.Files)
            {
                await using var contenido = archivo.OpenReadStream();
                var sha = await SHA256.HashDataAsync(contenido, request.HttpContext.RequestAborted);
                resumen.AppendData(System.Text.Encoding.UTF8.GetBytes($"a:{archivo.Name}:{archivo.FileName}:{Convert.ToHexStringLower(sha)}\u001e"));
            }
            return Convert.ToHexStringLower(resumen.GetHashAndReset());
        }
        request.EnableBuffering();
        request.Body.Position = 0;
        var hash = await SHA256.HashDataAsync(request.Body, request.HttpContext.RequestAborted);
        request.Body.Position = 0;
        return Convert.ToHexStringLower(hash);
    }
}

/// <summary>Borra las claves de idempotencia de más de 7 días.</summary>
public sealed class LimpiezaClavesIdempotencia(AppDbContext db, TimeProvider reloj)
{
    public Task<int> EjecutarAsync(CancellationToken cancellationToken = default)
    {
        var limite = reloj.GetUtcNow().UtcDateTime - FiltroIdempotencia.Vigencia;
        return db.ClavesIdempotencia.Where(c => c.CreadaEn < limite).ExecuteDeleteAsync(cancellationToken);
    }
}

/// <summary>Corre <see cref="LimpiezaClavesIdempotencia"/> al arrancar y luego cada 24 horas.</summary>
public sealed class LimpiezaClavesIdempotenciaWorker(IServiceScopeFactory scopes, ILogger<LimpiezaClavesIdempotenciaWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var temporizador = new PeriodicTimer(TimeSpan.FromHours(24));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var borradas = await scope.ServiceProvider.GetRequiredService<LimpiezaClavesIdempotencia>().EjecutarAsync(stoppingToken);
                log.LogInformation("Limpieza de claves de idempotencia: {Borradas} borradas.", borradas);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogError(ex, "Falló la limpieza de claves de idempotencia; se intenta de nuevo en 24 horas.");
            }
        }
        while (await temporizador.WaitForNextTickAsync(stoppingToken));
    }
}
