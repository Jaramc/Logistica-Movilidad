using LogisticaBackend.Middleware;
using Microsoft.AspNetCore.RateLimiting;
using LogisticaBackend.Auth;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Interfaces;
using LogisticaBackend.Services.Expedientes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;

namespace LogisticaBackend.Controllers;

/// <param name="Coincide">true si el SHA-256 del JSON guardado es el que se guardó con él.</param>
public record VerificacionExpedienteDto(int ViajeId, int Numero, string Sha256Guardado, string Sha256Calculado, bool Coincide,
    string Sha256PdfGuardado, string? Sha256PdfCalculado, bool PdfCoincide, DateTime GeneradoEn);

/// <summary>
/// Expediente del viaje (fase 3, bloque 4). Sin <c>numero</c>, el más reciente; los de aprobaciones
/// anteriores siguen disponibles con su número. Mismos encabezados seguros que los archivos de soportes.
/// </summary>
[ApiController]
[Route("api/viajes/{id:int}")]
public class ExpedienteController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IAlmacenArchivos _almacen;

    public ExpedienteController(AppDbContext db, IAlmacenArchivos almacen)
    {
        _db = db;
        _almacen = almacen;
    }

    [HttpGet("expediente.pdf")]
    [EnableRateLimiting(LimitesPeticiones.PoliticaExportacion)]
    [Authorize(Policy = Politicas.PuedeLeer)]
    [Produces("application/pdf")]
    public async Task<IActionResult> Pdf(int id, [FromQuery] int? numero, CancellationToken cancellationToken)
    {
        var e = await BuscarAsync(id, numero, cancellationToken);
        if (e is null) return NoEncontrado();
        Stream contenido;
        try
        {
            contenido = _almacen.Abrir(e.RutaPdf);
        }
        catch (IOException)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: "No encontrado", detail: "El PDF del expediente no está en el almacén.");
        }
        Encabezados($"expediente-viaje-{id}-{e.Numero}.pdf");
        return File(contenido, "application/pdf");
    }

    [HttpGet("expediente.json")]
    [EnableRateLimiting(LimitesPeticiones.PoliticaExportacion)]
    [Authorize(Policy = Politicas.PuedeLeer)]
    [Produces("application/json")]
    public async Task<IActionResult> Json(int id, [FromQuery] int? numero, CancellationToken cancellationToken)
    {
        var e = await BuscarAsync(id, numero, cancellationToken);
        if (e is null) return NoEncontrado();
        Encabezados($"expediente-viaje-{id}-{e.Numero}.json");
        // Los bytes exactos que se firmaron con el hash: no se vuelven a serializar.
        return File(System.Text.Encoding.UTF8.GetBytes(e.Json), "application/json");
    }

    [HttpGet("expediente/verificar")]
    [Authorize(Policy = Politicas.PuedeLeer)]
    [ProducesResponseType(typeof(VerificacionExpedienteDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Verificar(int id, [FromQuery] int? numero, CancellationToken cancellationToken)
    {
        var e = await BuscarAsync(id, numero, cancellationToken);
        if (e is null) return NoEncontrado();
        var calculado = JsonExpediente.Sha256(e.Json);
        string? pdf = null;
        try
        {
            await using var archivo = _almacen.Abrir(e.RutaPdf);
            pdf = Convert.ToHexStringLower(await System.Security.Cryptography.SHA256.HashDataAsync(archivo, cancellationToken));
        }
        catch (IOException)
        {
            // Sin el PDF en el almacén, la verificación del PDF falla; la del JSON sigue valiendo.
        }
        return Ok(new VerificacionExpedienteDto(id, e.Numero, e.Sha256Json, calculado, calculado == e.Sha256Json,
            e.Sha256Pdf, pdf, pdf == e.Sha256Pdf, DateTime.SpecifyKind(e.GeneradoEn, DateTimeKind.Utc)));
    }

    private Task<ExpedienteViaje?> BuscarAsync(int viajeId, int? numero, CancellationToken ct) =>
        _db.ExpedientesViaje.AsNoTracking()
            .Where(e => e.ViajeId == viajeId && (numero == null || e.Numero == numero))
            .OrderByDescending(e => e.Numero)
            .FirstOrDefaultAsync(ct);

    private void Encabezados(string nombre)
    {
        Response.Headers[HeaderNames.XContentTypeOptions] = "nosniff";
        Response.Headers[HeaderNames.CacheControl] = "private, no-store";
        Response.Headers[HeaderNames.ContentDisposition] = new ContentDispositionHeaderValue("inline") { FileNameStar = nombre }.ToString();
    }

    private ObjectResult NoEncontrado() =>
        Problem(statusCode: StatusCodes.Status404NotFound, title: "No encontrado", detail: "El viaje no tiene expediente.");
}
