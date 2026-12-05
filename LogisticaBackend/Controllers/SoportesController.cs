using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using LogisticaBackend.Auth;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Domain.Services;
using LogisticaBackend.DTOs;
using LogisticaBackend.Interfaces;
using LogisticaBackend.Middleware;
using LogisticaBackend.Services;

namespace LogisticaBackend.Controllers;

/// <summary>
/// Bandeja de soportes en el panel (bloque 8): soportes de un viaje, sus archivos, y aceptar o
/// rechazar. Aceptar y rechazar usan xmin (Version) y no se permiten en viajes aprobados o saldados.
/// </summary>
[ApiController]
[Produces("application/json")]
public class SoportesController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IAlmacenArchivos _almacen;
    private readonly IAuditoriaService _auditoria;
    private readonly TimeProvider _reloj;
    private readonly IReevaluadorAlertas _alertas;

    public SoportesController(AppDbContext db, IAlmacenArchivos almacen, IAuditoriaService auditoria, TimeProvider reloj, IReevaluadorAlertas alertas)
    {
        _alertas = alertas;
        _db = db;
        _almacen = almacen;
        _auditoria = auditoria;
        _reloj = reloj;
    }

    [HttpGet("api/viajes/{viajeId:int}/soportes")]
    [Authorize(Policy = Politicas.PuedeLeer)]
    [ProducesResponseType(typeof(SoportesViajeDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ListarDelViaje(int viajeId, CancellationToken cancellationToken)
    {
        if (!await _db.Viajes.AnyAsync(v => v.Id == viajeId, cancellationToken)) return NoEncontrado("El viaje no existe.");

        var soportes = await _db.Soportes.AsNoTracking().Include(s => s.Archivos)
            .Where(s => s.ViajeId == viajeId).OrderBy(s => s.RecibidoEn).ThenBy(s => s.Id)
            .ToListAsync(cancellationToken);
        var nombres = await NombresAsync(soportes.SelectMany(s => new[] { s.AceptadoPorUsuarioId, s.RechazadoPorUsuarioId }), cancellationToken);
        var totalPlanilla = await _db.Planillas.Where(p => p.ViajeId == viajeId).Select(p => (decimal?)p.TotalGastos).FirstOrDefaultAsync(cancellationToken);
        var fotos = await _db.SoporteArchivos.AsNoTracking().Where(a => a.ViajeId == viajeId).OrderBy(a => a.Id).ToListAsync(cancellationToken);
        var marcas = await MarcasAsync(soportes.Select(s => s.Id).ToList(), cancellationToken);

        return Ok(new SoportesViajeDto(
            soportes.Select(s => ADto(s, nombres, marcas)).ToList(),
            soportes.Where(s => s.Estado == EstadoSoporte.Aceptado).Sum(s => s.ValorAceptado ?? 0m),
            totalPlanilla,
            fotos.Select(a => new ArchivoSoporteDto(a.Id, a.NombreArchivo, a.ContentType, a.TamanoBytes,
                $"/api/viajes/{viajeId}/archivos/{a.Id}", Original: true)).ToList()));
    }

    /// <summary>Sirve un archivo de un soporte. La ruta del almacén sale de la base; el cliente solo da ids.</summary>
    [HttpGet("api/soportes/{id:int}/archivos/{archivoId:long}")]
    [Authorize(Policy = Politicas.PuedeLeer)]
    [Produces("image/jpeg", "image/png", "image/heic", "application/pdf")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ArchivoDeSoporte(int id, long archivoId, CancellationToken cancellationToken)
    {
        var archivo = await _db.SoporteArchivos.AsNoTracking().FirstOrDefaultAsync(a => a.Id == archivoId && a.SoporteId == id, cancellationToken);
        return archivo is null ? NoEncontrado("El archivo no existe.") : Servir(archivo);
    }

    /// <summary>Sirve una foto de la planilla de un viaje enviada desde la app.</summary>
    [HttpGet("api/viajes/{viajeId:int}/archivos/{archivoId:long}")]
    [Authorize(Policy = Politicas.PuedeLeer)]
    [Produces("image/jpeg", "image/png", "image/heic", "application/pdf")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ArchivoDeViaje(int viajeId, long archivoId, CancellationToken cancellationToken)
    {
        var archivo = await _db.SoporteArchivos.AsNoTracking().FirstOrDefaultAsync(a => a.Id == archivoId && a.ViajeId == viajeId, cancellationToken);
        return archivo is null ? NoEncontrado("El archivo no existe.") : Servir(archivo);
    }

    [HttpPost("api/soportes/{id:int}/aceptar")]
    [Authorize(Policy = Politicas.PuedeRevisar)]
    [ProducesResponseType(typeof(SoporteDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Aceptar(int id, [FromBody] AceptarSoporteDto dto, CancellationToken cancellationToken) =>
        await RevisarAsync(id, dto.Version, soporte =>
        {
            var valor = dto.ValorAceptado ?? soporte.ValorLeido;
            if (valor is null)
            {
                return Problemas.Validacion(HttpContext, new Dictionary<string, string[]>
                {
                    ["valorAceptado"] = ["El soporte no tiene valor leído: indica el valor que aceptas y la justificación."],
                });
            }
            valor = CalculadoraLiquidacion.Redondear(valor.Value);
            var justificacion = string.IsNullOrWhiteSpace(dto.Justificacion) ? null : dto.Justificacion.Trim();
            if (valor != soporte.ValorLeido && justificacion is null)
            {
                return Problemas.Validacion(HttpContext, new Dictionary<string, string[]>
                {
                    ["justificacion"] = ["Si aceptas un valor distinto del leído, la justificación es obligatoria."],
                });
            }

            var anterior = new { estado = soporte.Estado.ToString(), soporte.ValorAceptado, soporte.CategoriaCorregida };
            // Corrección de la categoría (fase 3): la del conductor se conserva; si la corregida es la
            // misma, no se guarda nada. Sin el campo, queda la corrección que hubiera.
            if (!string.IsNullOrWhiteSpace(dto.Categoria))
            {
                var corregida = dto.Categoria.Trim().ToUpperInvariant();
                soporte.CategoriaCorregida = corregida == ConciliacionViaje.Categoria(soporte.CategoriaConductor) ? null : corregida;
            }
            var usuarioId = IdActual();
            soporte.Estado = EstadoSoporte.Aceptado;
            soporte.ValorAceptado = valor;
            soporte.JustificacionAceptacion = justificacion;
            soporte.AceptadoPorUsuarioId = usuarioId;
            soporte.AceptadoEn = _reloj.GetUtcNow().UtcDateTime;
            soporte.MotivoRechazo = null;
            soporte.RechazadoPorUsuarioId = null;
            soporte.RechazadoEn = null;
            Outbox.Encolar(_db, soporte.Viaje!.ConductorId, "SoporteAceptado", soporte.AceptadoEn.Value);
            _auditoria.Registrar(AccionesAuditoria.SoporteAceptado, true, usuarioId, "Soporte", soporte.Id.ToString(),
                new { anterior, valorAceptado = valor, soporte.ValorLeido, justificacion, soporte.CategoriaConductor, soporte.CategoriaCorregida });
            return null;
        }, cancellationToken);

    [HttpPost("api/soportes/{id:int}/rechazar")]
    [Authorize(Policy = Politicas.PuedeRevisar)]
    [ProducesResponseType(typeof(SoporteDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Rechazar(int id, [FromBody] RechazarSoporteDto dto, CancellationToken cancellationToken) =>
        await RevisarAsync(id, dto.Version, soporte =>
        {
            var anterior = new { estado = soporte.Estado.ToString(), soporte.ValorAceptado };
            var usuarioId = IdActual();
            soporte.Estado = EstadoSoporte.Rechazado;
            soporte.MotivoRechazo = dto.Motivo.Trim();
            soporte.RechazadoPorUsuarioId = usuarioId;
            soporte.RechazadoEn = _reloj.GetUtcNow().UtcDateTime;
            soporte.ValorAceptado = null;
            soporte.JustificacionAceptacion = null;
            soporte.AceptadoPorUsuarioId = null;
            soporte.AceptadoEn = null;
            Outbox.Encolar(_db, soporte.Viaje!.ConductorId, "SoporteRechazado", soporte.RechazadoEn.Value);
            _auditoria.Registrar(AccionesAuditoria.SoporteRechazado, true, usuarioId, "Soporte", soporte.Id.ToString(),
                new { anterior, motivo = soporte.MotivoRechazo });
            return null;
        }, cancellationToken);

    /// <summary>
    /// H36: toma el conductor y el viaje del soporte (orden único) y solo después lo carga y revisa el
    /// estado del viaje. Si la aprobación llegó antes, aquí se ve el viaje aprobado y se responde 409.
    /// <paramref name="aplicar"/> cambia el soporte y registra la auditoría, o devuelve un problema.
    /// La operación, su auditoría y las alertas van en una sola transacción.
    /// </summary>
    private async Task<IActionResult> RevisarAsync(int id, uint version, Func<Soporte, IActionResult?> aplicar, CancellationToken ct)
    {
        // El viaje de un soporte no cambia: se lee sin bloqueo para tomarlo primero.
        var viajeId = await _db.Soportes.AsNoTracking().Where(s => s.Id == id).Select(s => (int?)s.ViajeId).FirstOrDefaultAsync(ct);
        if (viajeId is null) return NoEncontrado("El soporte no existe.");

        IActionResult? problema = null;
        await _alertas.EnTransaccionAsync(viajeId.Value, async () =>
        {
            var (soporte, p) = await CargarParaRevisarAsync(id, version, ct);
            problema = p ?? aplicar(soporte!);
            if (problema is not null) return false;
            await _db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return problema ?? Ok(await DtoAsync(id, ct));
    }

    // ---------------------------------------------------------------- auxiliares

    /// <summary>
    /// Carga el soporte rastreado con la versión que mandó el cliente (xmin) y valida que se pueda
    /// revisar. Se llama con el conductor y el viaje ya tomados: el estado del viaje que lee es el final.
    /// </summary>
    private async Task<(Soporte? Soporte, IActionResult? Problema)> CargarParaRevisarAsync(int id, uint version, CancellationToken ct)
    {
        var soporte = await _db.Soportes.Include(s => s.Viaje).FirstOrDefaultAsync(s => s.Id == id, ct);
        if (soporte is null) return (null, NoEncontrado("El soporte no existe."));
        if (soporte.Viaje!.Estado is EstadoViaje.Aprobado or EstadoViaje.Saldado)
        {
            return (null, Problemas.Crear(HttpContext, StatusCodes.Status409Conflict, "Viaje ya aprobado",
                "El viaje ya fue aprobado; sus soportes no se pueden cambiar."));
        }
        if (soporte.Estado == EstadoSoporte.Recibido)
        {
            return (null, Problemas.Crear(HttpContext, StatusCodes.Status409Conflict, "Soporte sin leer",
                "El soporte todavía se está leyendo. Intenta de nuevo en un minuto."));
        }
        // Si otra persona lo cambió desde que el cliente lo leyó, SaveChanges lanza
        // DbUpdateConcurrencyException y el manejador global responde 409.
        _db.Entry(soporte).Property(s => s.Version).OriginalValue = version;
        return (soporte, null);
    }

    private IActionResult Servir(SoporteArchivo archivo)
    {
        Stream contenido;
        try
        {
            contenido = _almacen.Abrir(archivo.RutaAlmacen);
        }
        catch (IOException)
        {
            return NoEncontrado("El archivo no está en el almacén.");
        }
        Response.Headers[HeaderNames.XContentTypeOptions] = "nosniff";
        Response.Headers[HeaderNames.CacheControl] = "private, no-store";
        Response.Headers[HeaderNames.ContentDisposition] =
            new ContentDispositionHeaderValue("inline") { FileNameStar = archivo.NombreArchivo }.ToString();
        return File(contenido, archivo.ContentType);
    }

    private async Task<SoporteDto> DtoAsync(int id, CancellationToken ct)
    {
        var s = await _db.Soportes.AsNoTracking().Include(x => x.Archivos).FirstAsync(x => x.Id == id, ct);
        return ADto(s, await NombresAsync([s.AceptadoPorUsuarioId, s.RechazadoPorUsuarioId], ct), await MarcasAsync([s.Id], ct));
    }

    /// <summary>
    /// Fase 3: la columna "Marcas" muestra las alertas vigentes (no resueltas) de cada soporte, con su
    /// código y su texto, hasta que exista la pestaña Alertas del viaje.
    /// </summary>
    private async Task<ILookup<int, MarcaSoporteDto>> MarcasAsync(List<int> soportes, CancellationToken ct) =>
        (await _db.AlertasViaje.AsNoTracking()
            .Where(a => a.SoporteId != null && soportes.Contains(a.SoporteId.Value) && a.Estado != EstadoAlerta.Resuelta)
            .OrderBy(a => a.Codigo).ThenBy(a => a.Id)
            .Select(a => new { SoporteId = a.SoporteId!.Value, a.Codigo, a.Detalle })
            .ToListAsync(ct))
        .ToLookup(a => a.SoporteId, a => new MarcaSoporteDto(a.Codigo, a.Detalle));

    private async Task<Dictionary<Guid, string>> NombresAsync(IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var lista = ids.OfType<Guid>().Distinct().ToList();
        return lista.Count == 0
            ? []
            : await _db.Users.AsNoTracking().Where(u => lista.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.NombreCompleto, ct);
    }

    private static SoporteDto ADto(Soporte s, IReadOnlyDictionary<Guid, string> nombres, ILookup<int, MarcaSoporteDto> marcas)
    {
        HashSet<string> originales;
        try
        {
            using var doc = JsonDocument.Parse(s.SnapshotOriginal);
            originales = doc.RootElement.TryGetProperty("adjuntos", out var adjuntos)
                ? adjuntos.EnumerateArray().Select(a => a.GetProperty("sha256").GetString()!).ToHashSet()
                : [];
        }
        catch (JsonException)
        {
            originales = [];
        }

        string? Nombre(Guid? id) => id is { } g && nombres.TryGetValue(g, out var n) ? n : null;

        return new SoporteDto(
            s.Id, s.ViajeId, s.Tipo.ToString(), s.ValorConductor, s.CategoriaConductor, s.Nota, s.NombreVendedor,
            s.DocumentoVendedor, s.CelularVendedor, s.CapturadoEn, s.RecibidoEn, s.Estado.ToString(), s.ValorLeido,
            s.NitProveedor, s.DvProveedor, s.NombreProveedor, s.Cufe, s.FechaFactura, s.NumeroFactura,
            s.FuenteLectura.ToString(), s.ConfianzaLectura, s.ValorAceptado, s.JustificacionAceptacion,
            Nombre(s.AceptadoPorUsuarioId), s.AceptadoEn, s.MotivoRechazo, Nombre(s.RechazadoPorUsuarioId), s.RechazadoEn,
            s.EditadoDespuesDeEnviar, s.Version,
            s.Archivos.OrderBy(a => a.Id).Select(a => new ArchivoSoporteDto(a.Id, a.NombreArchivo, a.ContentType, a.TamanoBytes,
                $"/api/soportes/{s.Id}/archivos/{a.Id}", originales.Contains(a.Sha256))).ToList(),
            marcas[s.Id].ToList(),
            s.CategoriaCorregida,
            s.EditadoTrasAprobacion);
    }

    private Guid? IdActual()
    {
        var valor = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(valor, out var id) ? id : null;
    }

    private ObjectResult NoEncontrado(string detalle) =>
        Problemas.Crear(HttpContext, StatusCodes.Status404NotFound, "No encontrado", detalle);
}
