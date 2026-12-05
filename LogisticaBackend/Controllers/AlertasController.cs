using LogisticaBackend.Auth;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.DTOs;
using LogisticaBackend.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LogisticaBackend.Controllers;

/// <summary>Alertas del viaje y su decisión (fase 3, bloque 3). Nada de esto se publica en SharePoint.</summary>
[ApiController]
[Route("api/viajes/{id:int}/alertas")]
[Produces("application/json")]
public class AlertasController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IReevaluadorAlertas _alertas;
    private readonly IAuditoriaService _auditoria;
    private readonly TimeProvider _reloj;

    public AlertasController(AppDbContext db, IReevaluadorAlertas alertas, IAuditoriaService auditoria, TimeProvider reloj)
    {
        _db = db;
        _alertas = alertas;
        _auditoria = auditoria;
        _reloj = reloj;
    }

    [HttpGet]
    [Authorize(Policy = Politicas.PuedeLeer)]
    [ProducesResponseType(typeof(AlertasViajeDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Listar(int id, CancellationToken cancellationToken)
    {
        if (!await _db.Viajes.AnyAsync(v => v.Id == id, cancellationToken)) return NoEncontrado("El viaje no existe.");
        return Ok(await ADtoAsync(id, cancellationToken));
    }

    /// <summary>
    /// Aceptar ("lo reviso y lo doy por bueno") o Rechazar ("es un problema real"), con comentario.
    /// Una alerta roja solo la acepta un Administrador. Rechazar la alerta de un soporte no rechaza el
    /// soporte. Auditado en la misma transacción, con xmin.
    /// </summary>
    [HttpPost("{alertaId:long}/decidir")]
    [Authorize(Policy = Politicas.PuedeRevisar)]
    [ProducesResponseType(typeof(AlertasViajeDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Decidir(int id, long alertaId, [FromBody] DecidirAlertaDto dto, CancellationToken cancellationToken)
    {
        // La decisión, su auditoría y el semáforo, en una sola transacción, con el conductor y el viaje
        // tomados antes de leer la alerta (orden único).
        IActionResult? problema = null;
        bool No(IActionResult p) { problema = p; return false; }
        await _alertas.EnTransaccionAsync(id, async () =>
        {
            var alerta = await _db.AlertasViaje.FirstOrDefaultAsync(a => a.Id == alertaId && a.ViajeId == id, cancellationToken);
            if (alerta is null) return No(NoEncontrado("La alerta no existe en este viaje."));
            if (alerta.Estado == EstadoAlerta.Resuelta)
            {
                return No(Problem(statusCode: StatusCodes.Status409Conflict, title: "Alerta resuelta",
                    detail: "La alerta ya se resolvió sola; no hay nada que decidir."));
            }
            var aceptar = dto.Decision == "Aceptar";
            if (aceptar && alerta.Nivel == NivelAlerta.Roja && !User.IsInRole(Roles.Administrador))
            {
                return No(Problem(statusCode: StatusCodes.Status403Forbidden, title: "Solo Administrador",
                    detail: "Una alerta roja solo la puede aceptar un Administrador."));
            }

            // Si otra persona la cambió (o el reevaluador la reabrió) desde que el cliente la leyó: 409.
            _db.Entry(alerta).Property(a => a.Version).OriginalValue = dto.Version;
            var anterior = new { estado = alerta.Estado.ToString(), alerta.DecididaPor, alerta.DecididaEn, alerta.Comentario };
            var usuarioId = IdActual();
            var ahora = _reloj.GetUtcNow().UtcDateTime;
            alerta.Estado = aceptar ? EstadoAlerta.Aceptada : EstadoAlerta.Rechazada;
            alerta.DecididaPor = usuarioId;
            alerta.DecididaEn = ahora;
            alerta.Comentario = dto.Comentario.Trim();
            alerta.ActualizadaEn = ahora;
            _db.Auditoria.Add(_auditoria.Crear(AccionesAuditoria.AlertaDecidida, true, usuarioId, "AlertaViaje", alerta.Id.ToString(),
                new { viajeId = id, alerta.Codigo, alerta.Clave, nivel = alerta.Nivel.ToString(), decision = alerta.Estado.ToString(), anterior }));

            await _db.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
        if (problema is not null) return problema;
        return Ok(await ADtoAsync(id, cancellationToken));
    }

    private async Task<AlertasViajeDto> ADtoAsync(int viajeId, CancellationToken ct)
    {
        var semaforo = await _db.Viajes.AsNoTracking().Where(v => v.Id == viajeId).Select(v => v.Semaforo).FirstAsync(ct);
        var alertas = await _db.AlertasViaje.AsNoTracking().Where(a => a.ViajeId == viajeId)
            .OrderBy(a => a.Estado == EstadoAlerta.Resuelta).ThenByDescending(a => a.Nivel).ThenBy(a => a.Codigo).ThenBy(a => a.Id)
            .ToListAsync(ct);
        var ids = alertas.Select(a => a.DecididaPor).OfType<Guid>().Distinct().ToList();
        var nombres = ids.Count == 0 ? [] : await _db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.NombreCompleto, ct);

        return new AlertasViajeDto(viajeId, semaforo.ToString(), alertas.Count(a => a.Estado == EstadoAlerta.Abierta),
            alertas.Select(a => new AlertaDto(a.Id, a.ViajeId, a.SoporteId, a.Codigo, a.Clave, a.Nivel.ToString(), a.Detalle, a.Estado.ToString(),
                a.DecididaPor, a.DecididaPor is { } u && nombres.TryGetValue(u, out var n) ? n : null, a.DecididaEn, a.Comentario,
                a.CreadaEn, a.ActualizadaEn, a.Version)).ToList());
    }

    private Guid? IdActual()
    {
        var valor = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(valor, out var id) ? id : null;
    }

    private ObjectResult NoEncontrado(string detalle) =>
        Problem(statusCode: StatusCodes.Status404NotFound, title: "No encontrado", detail: detalle);
}
