using LogisticaBackend.Auth;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Domain.Services;
using LogisticaBackend.DTOs;
using LogisticaBackend.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LogisticaBackend.Controllers;

/// <summary>Conciliación del viaje y justificaciones sin soporte (fase 3, bloque 1).</summary>
[ApiController]
[Route("api/viajes/{id:int}")]
[Produces("application/json")]
public class ConciliacionController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IConciliacionService _conciliacion;
    private readonly IAuditoriaService _auditoria;
    private readonly TimeProvider _reloj;
    private readonly IReevaluadorAlertas _alertas;

    public ConciliacionController(AppDbContext db, IConciliacionService conciliacion, IAuditoriaService auditoria, TimeProvider reloj,
        IReevaluadorAlertas alertas)
    {
        _alertas = alertas;
        _db = db;
        _conciliacion = conciliacion;
        _auditoria = auditoria;
        _reloj = reloj;
    }

    /// <summary>Tabla por categoría (declarado, soportado, justificado, diferencia), totales y justificaciones, vigentes y anuladas.</summary>
    [HttpGet("conciliacion")]
    [Authorize(Policy = Politicas.PuedeLeer)]
    [ProducesResponseType(typeof(ConciliacionViajeDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Obtener(int id, CancellationToken cancellationToken)
    {
        var viaje = await _db.Viajes.AsNoTracking().FirstOrDefaultAsync(v => v.Id == id, cancellationToken);
        if (viaje is null) return NoEncontrado("El viaje no existe.");
        return Ok(await ADtoAsync(viaje, cancellationToken));
    }

    /// <summary>
    /// Reconoce un valor sin soporte en una categoría. Solo en modo Soportes y con el viaje sin aprobar.
    /// El valor no puede pasar de lo que la categoría tiene sin cubrir (declarado − soportado − justificado).
    /// </summary>
    [HttpPost("justificaciones")]
    [Authorize(Policy = Politicas.PuedeRevisar)]
    [ProducesResponseType(typeof(ConciliacionViajeDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Justificar(int id, [FromBody] RegistrarJustificacionDto dto, CancellationToken cancellationToken)
    {
        var viaje = await _db.Viajes.FirstOrDefaultAsync(v => v.Id == id, cancellationToken);
        if (viaje is null) return NoEncontrado("El viaje no existe.");
        if (ValidarModificable(viaje) is { } problema) return problema;

        var categoria = dto.Categoria.Trim().ToUpperInvariant();
        var valor = CalculadoraLiquidacion.Redondear(dto.Valor);
        var actual = await _conciliacion.CalcularAsync(id, viaje.Flete, cancellationToken);
        var porJustificar = actual.Categorias.FirstOrDefault(c => c.Categoria == categoria)?.PorJustificar ?? 0m;
        if (valor > porJustificar)
        {
            return Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "Valor mayor que la diferencia",
                detail: $"En {categoria} quedan {porJustificar:N0} sin soporte; la justificación no puede pasar de ese valor.");
        }

        var ahora = _reloj.GetUtcNow().UtcDateTime;
        var justificacion = new JustificacionSinSoporte
        {
            ViajeId = id,
            Categoria = categoria,
            Valor = valor,
            Texto = dto.Texto.Trim(),
            CreadaPorUsuarioId = IdActual(),
            CreadaEn = ahora,
        };
        _db.JustificacionesSinSoporte.Add(justificacion);
        // Reescribe la fila del viaje: dos justificaciones simultáneas (o una aprobación) chocan por
        // el xmin y la segunda recibe 409, así no se pasa del tope entre las dos.
        viaje.ActualizadoEn = ahora;
        // Fase 3, bloque 7: la operación, su auditoría y las alertas, en una sola transacción.
        await _alertas.EnTransaccionAsync(id, async () =>
        {
            await _db.SaveChangesAsync(cancellationToken);
            _auditoria.Registrar(AccionesAuditoria.JustificacionRegistrada, true, IdActual(), "Viaje", id.ToString(),
                new { viajeId = id, justificacionId = justificacion.Id, categoria, valor });
            await _db.SaveChangesAsync(cancellationToken);
        }, cancellationToken);

        return StatusCode(StatusCodes.Status201Created, await ADtoAsync(viaje, cancellationToken));
    }

    /// <summary>Anula una justificación (deja de contar). Nunca se borra.</summary>
    [HttpPost("justificaciones/{justificacionId:int}/anular")]
    [Authorize(Policy = Politicas.PuedeRevisar)]
    [ProducesResponseType(typeof(ConciliacionViajeDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Anular(int id, int justificacionId, [FromBody] AnularJustificacionDto dto, CancellationToken cancellationToken)
    {
        var viaje = await _db.Viajes.FirstOrDefaultAsync(v => v.Id == id, cancellationToken);
        if (viaje is null) return NoEncontrado("El viaje no existe.");
        var justificacion = await _db.JustificacionesSinSoporte.FirstOrDefaultAsync(j => j.Id == justificacionId && j.ViajeId == id, cancellationToken);
        if (justificacion is null) return NoEncontrado("La justificación no existe en este viaje.");
        if (ValidarModificable(viaje) is { } problema) return problema;
        if (!justificacion.Vigente)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "Ya anulada", detail: "La justificación ya fue anulada.");
        }

        var ahora = _reloj.GetUtcNow().UtcDateTime;
        justificacion.AnuladaEn = ahora;
        justificacion.AnuladaPorUsuarioId = IdActual();
        justificacion.MotivoAnulacion = dto.Motivo.Trim();
        viaje.ActualizadoEn = ahora;
        // Fase 3, bloque 7: la operación, su auditoría y las alertas, en una sola transacción.
        await _alertas.EnTransaccionAsync(id, async () =>
        {
            await _db.SaveChangesAsync(cancellationToken);
            _auditoria.Registrar(AccionesAuditoria.JustificacionAnulada, true, IdActual(), "Viaje", id.ToString(),
                new { viajeId = id, justificacionId, justificacion.Categoria, justificacion.Valor });
            await _db.SaveChangesAsync(cancellationToken);
        }, cancellationToken);

        return Ok(await ADtoAsync(viaje, cancellationToken));
    }

    // ---------------------------------------------------------------- auxiliares

    private ObjectResult? ValidarModificable(Viaje viaje)
    {
        if (viaje.ModoLiquidacion != ModoLiquidacion.Soportes)
        {
            return Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "Viaje en modo Planilla",
                detail: "Las justificaciones sin soporte solo aplican a los viajes que se liquidan con soportes.");
        }
        if (viaje.Estado is not (EstadoViaje.Abierto or EstadoViaje.EnRevision))
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "Viaje ya aprobado",
                detail: "El viaje ya fue aprobado; reábrelo para cambiar las justificaciones.");
        }
        return null;
    }

    private async Task<ConciliacionViajeDto> ADtoAsync(Viaje viaje, CancellationToken cancellationToken)
    {
        var r = await _conciliacion.CalcularAsync(viaje.Id, viaje.Flete, cancellationToken);
        var justificaciones = await _db.JustificacionesSinSoporte.AsNoTracking()
            .Where(j => j.ViajeId == viaje.Id)
            .OrderBy(j => j.CreadaEn).ThenBy(j => j.Id)
            .Select(j => new JustificacionSinSoporteDto(j.Id, j.Categoria, j.Valor, j.Texto, j.CreadaPorUsuarioId, j.CreadaEn,
                j.AnuladaEn == null, j.AnuladaEn, j.AnuladaPorUsuarioId, j.MotivoAnulacion))
            .ToListAsync(cancellationToken);

        return new ConciliacionViajeDto(
            viaje.Id,
            viaje.ModoLiquidacion.ToString(),
            r.Categorias.Select(c => new CategoriaConciliacionDto(c.Categoria, c.Declarado, c.Soportado, c.PorRegla, c.Diferencia, c.Justificado, c.PorJustificar)).ToList(),
            r.TotalDeclarado, r.TotalSoportado, r.Porcentaje, r.TotalJustificado, r.Calculado, r.TotalTraslados, r.SaldoViajeCalculado,
            r.TotalGastosEscrito, r.SaldoNuevoDeclarado,
            justificaciones);
    }

    private Guid? IdActual()
    {
        var valor = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(valor, out var id) ? id : null;
    }

    private ObjectResult NoEncontrado(string detalle) =>
        Problem(statusCode: StatusCodes.Status404NotFound, title: "No encontrado", detail: detalle);
}
