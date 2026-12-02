using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using LogisticaBackend.Auth;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.DTOs;
using LogisticaBackend.Middleware;
using LogisticaBackend.Services;
using LogisticaBackend.SharePoint;

namespace LogisticaBackend.Controllers;

/// <summary>Reportes que los conductores envían desde la app (bloque 8): listar y responder.</summary>
[ApiController]
[Route("api/reportes-conductores")]
[Produces("application/json")]
public class ReportesConductoresController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IAuditoriaService _auditoria;
    private readonly TimeProvider _reloj;

    public ReportesConductoresController(AppDbContext db, IAuditoriaService auditoria, TimeProvider reloj)
    {
        _db = db;
        _auditoria = auditoria;
        _reloj = reloj;
    }

    /// <summary>Por defecto solo los pendientes, del más antiguo al más reciente.</summary>
    [HttpGet]
    [Authorize(Policy = Politicas.PuedeLeer)]
    [ProducesResponseType(typeof(IReadOnlyList<ReporteConductorDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Listar([FromQuery] string? estado, CancellationToken cancellationToken)
    {
        var consulta = _db.ReportesConductor.AsNoTracking().Include(r => r.Conductor).AsQueryable();
        if (string.IsNullOrWhiteSpace(estado) || Enum.TryParse<EstadoReporteConductor>(estado, out _))
        {
            var filtro = string.IsNullOrWhiteSpace(estado) ? EstadoReporteConductor.Pendiente : Enum.Parse<EstadoReporteConductor>(estado);
            consulta = consulta.Where(r => r.Estado == filtro);
        }
        else if (!string.Equals(estado, "Todos", StringComparison.OrdinalIgnoreCase))
        {
            return Problemas.Validacion(HttpContext, new Dictionary<string, string[]> { ["estado"] = ["El estado debe ser Pendiente, Atendido o Todos."] });
        }

        var reportes = await consulta.OrderBy(r => r.CreadoEn).ThenBy(r => r.Id).Take(500).ToListAsync(cancellationToken);
        var ids = reportes.Select(r => r.AtendidoPorUsuarioId).OfType<Guid>().Distinct().ToList();
        var nombres = await _db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.NombreCompleto, cancellationToken);
        return Ok(reportes.Select(r => ADto(r, nombres)).ToList());
    }

    /// <summary>Responde el reporte y lo marca atendido. La respuesta se publica al conductor en el siguiente ciclo.</summary>
    [HttpPost("{id:int}/responder")]
    [Authorize(Policy = Politicas.PuedeRevisar)]
    [ProducesResponseType(typeof(ReporteConductorDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Responder(int id, [FromBody] ResponderReporteDto dto, CancellationToken cancellationToken)
    {
        var reporte = await _db.ReportesConductor.Include(r => r.Conductor).FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
        if (reporte is null) return Problemas.Crear(HttpContext, StatusCodes.Status404NotFound, "No encontrado", "El reporte no existe.");
        if (reporte.Estado == EstadoReporteConductor.Atendido)
        {
            return Problemas.Crear(HttpContext, StatusCodes.Status409Conflict, "Reporte ya atendido", "Este reporte ya fue respondido.");
        }
        _db.Entry(reporte).Property(r => r.Version).OriginalValue = dto.Version;

        var usuarioId = IdActual();
        reporte.Estado = EstadoReporteConductor.Atendido;
        reporte.Respuesta = dto.Respuesta.Trim();
        reporte.AtendidoPorUsuarioId = usuarioId;
        reporte.AtendidoEn = _reloj.GetUtcNow().UtcDateTime;
        Outbox.Encolar(_db, reporte.ConductorId, "ReporteAtendido", reporte.AtendidoEn.Value);
        // Fase 3, bloque 7: el reporte y su auditoría en el mismo SaveChanges.
        _auditoria.Registrar(AccionesAuditoria.ReporteConductorAtendido, true, usuarioId, "ReporteConductor", reporte.Id.ToString(),
            new { reporte.ConductorId, tipo = reporte.Tipo.ToString() });
        await _db.SaveChangesAsync(cancellationToken);

        var nombres = usuarioId is { } u
            ? await _db.Users.AsNoTracking().Where(x => x.Id == u).ToDictionaryAsync(x => x.Id, x => x.NombreCompleto, cancellationToken)
            : [];
        return Ok(ADto(reporte, nombres));
    }

    private static ReporteConductorDto ADto(ReporteConductor r, IReadOnlyDictionary<Guid, string> nombres) => new(
        r.Id, r.ConductorId, r.Conductor!.Codigo, r.Conductor.NombreCompleto, r.ViajeId, r.Tipo.ToString(), r.Valor, r.Fecha, r.Nota,
        r.Estado.ToString(), r.Respuesta,
        r.AtendidoPorUsuarioId is { } id && nombres.TryGetValue(id, out var nombre) ? nombre : null,
        r.AtendidoEn, r.CreadoEn, r.Version);

    private Guid? IdActual()
    {
        var valor = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(valor, out var id) ? id : null;
    }
}

/// <summary>Estado de la sincronización con SharePoint para el indicador del encabezado (solo Administrador).</summary>
[ApiController]
[Route("api/sharepoint")]
[Produces("application/json")]
public class SharePointController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly EstadoIntegracionSharePoint _estado;

    public SharePointController(AppDbContext db, EstadoIntegracionSharePoint estado)
    {
        _db = db;
        _estado = estado;
    }

    [HttpGet("estado")]
    [Authorize(Policy = Politicas.SoloAdministrador)]
    [ProducesResponseType(typeof(EstadoSincronizacionDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Estado(CancellationToken cancellationToken)
    {
        var listas = await _db.SyncEstados.AsNoTracking().OrderBy(s => s.Lista).ToListAsync(cancellationToken);
        var pendientes = await _db.PublicacionesPendientes.CountAsync(p => p.PublicadoEn == null, cancellationToken);
        var ultima = listas.Max(l => l.UltimaEjecucion);
        var error = listas.Where(l => l.UltimoError is not null).OrderByDescending(l => l.UltimaEjecucion).Select(l => $"{l.Lista}: {l.UltimoError}").FirstOrDefault();

        return Ok(new EstadoSincronizacionDto(
            _estado.Modo.ToString(),
            _estado.SincronizacionActiva ? null : EstadoIntegracionSharePoint.MensajeDeshabilitada,
            ultima,
            error,
            pendientes,
            listas.Select(l => new EstadoListaSharePointDto(l.Lista, l.UltimaEjecucion, l.UltimoError)).ToList()));
    }
}
