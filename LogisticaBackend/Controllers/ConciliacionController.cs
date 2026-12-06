using LogisticaBackend.Auth;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Domain.Services;
using LogisticaBackend.DTOs;
using LogisticaBackend.Services;
using LogisticaBackend.Services.Idempotencia;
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
    [Idempotente]
    [Authorize(Policy = Politicas.PuedeRevisar)]
    [ProducesResponseType(typeof(ConciliacionViajeDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Justificar(int id, [FromBody] RegistrarJustificacionDto dto, CancellationToken cancellationToken)
    {
        Viaje? viaje = null;
        IActionResult? problema = null;
        // H36: el estado y el tope se revisan con el conductor y el viaje ya tomados (orden único).
        await _alertas.EnTransaccionAsync(id, async () =>
        {
            viaje = await _db.Viajes.FirstOrDefaultAsync(v => v.Id == id, cancellationToken);
            problema = viaje is null ? NoEncontrado("El viaje no existe.") : ValidarModificable(viaje);
            if (problema is not null) return false;

            var categoria = dto.Categoria.Trim().ToUpperInvariant();
            var valor = CalculadoraLiquidacion.Redondear(dto.Valor);
            var actual = await _conciliacion.CalcularAsync(id, viaje!.Flete, cancellationToken);
            var porJustificar = actual.Categorias.FirstOrDefault(c => c.Categoria == categoria)?.PorJustificar ?? 0m;
            if (valor > porJustificar)
            {
                problema = Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "Valor mayor que la diferencia",
                    detail: $"En {categoria} quedan {porJustificar:N0} sin soporte; la justificación no puede pasar de ese valor.");
                return false;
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
            viaje.ActualizadoEn = ahora;
            // La operación, su auditoría y las alertas, en una sola transacción (la auditoría necesita el id).
            await _db.SaveChangesAsync(cancellationToken);
            _auditoria.Registrar(AccionesAuditoria.JustificacionRegistrada, true, IdActual(), "Viaje", id.ToString(),
                new { viajeId = id, justificacionId = justificacion.Id, categoria, valor });
            await _db.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);

        return problema ?? StatusCode(StatusCodes.Status201Created, await ADtoAsync(viaje!, cancellationToken));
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
        Viaje? viaje = null;
        IActionResult? problema = null;
        await _alertas.EnTransaccionAsync(id, async () =>
        {
            viaje = await _db.Viajes.FirstOrDefaultAsync(v => v.Id == id, cancellationToken);
            if (viaje is null)
            {
                problema = NoEncontrado("El viaje no existe.");
                return false;
            }
            var justificacion = await _db.JustificacionesSinSoporte.FirstOrDefaultAsync(j => j.Id == justificacionId && j.ViajeId == id, cancellationToken);
            problema = justificacion is null ? NoEncontrado("La justificación no existe en este viaje.") : ValidarModificable(viaje);
            if (problema is null && !justificacion!.Vigente)
            {
                problema = Problem(statusCode: StatusCodes.Status409Conflict, title: "Ya anulada", detail: "La justificación ya fue anulada.");
            }
            if (problema is not null) return false;

            var ahora = _reloj.GetUtcNow().UtcDateTime;
            justificacion!.AnuladaEn = ahora;
            justificacion.AnuladaPorUsuarioId = IdActual();
            justificacion.MotivoAnulacion = dto.Motivo.Trim();
            viaje.ActualizadoEn = ahora;
            _auditoria.Registrar(AccionesAuditoria.JustificacionAnulada, true, IdActual(), "Viaje", id.ToString(),
                new { viajeId = id, justificacionId, justificacion.Categoria, justificacion.Valor });
            await _db.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);

        return problema ?? Ok(await ADtoAsync(viaje!, cancellationToken));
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
