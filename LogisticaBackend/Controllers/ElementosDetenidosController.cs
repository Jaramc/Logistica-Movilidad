using System.Text.Json;
using LogisticaBackend.Auth;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.DTOs;
using LogisticaBackend.Middleware;
using LogisticaBackend.Services;
using LogisticaBackend.SharePoint;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LogisticaBackend.Controllers;

/// <summary>Elementos de SharePoint detenidos por una edición ajena o un error permanente (H24): listarlos y liberarlos (solo Administrador).</summary>
[ApiController]
[Route("api/sharepoint/detenidos")]
[Produces("application/json")]
[Authorize(Policy = Politicas.SoloAdministrador)]
public class ElementosDetenidosController(AppDbContext db, IAuditoriaService auditoria, TimeProvider reloj) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<ElementoDetenidoDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Listar(CancellationToken cancellationToken)
    {
        var detenidos = await db.ElementosDetenidosSharePoint.AsNoTracking()
            .Where(d => d.LiberadoEn == null)
            .OrderBy(d => d.DetenidoEn).ThenBy(d => d.Id)
            .ToListAsync(cancellationToken);
        var ediciones = detenidos.ToDictionary(d => d.Id, d => JsonSerializer.Deserialize<List<EdicionAjena>>(d.Ediciones) ?? []);

        var cuentas = detenidos.Select(d => (Guid?)d.CreadoPor)
            .Concat(ediciones.Values.SelectMany(e => e).Select(e => (Guid?)e.EditadoPor)).Distinct().ToList();
        var nombres = await db.Conductores.AsNoTracking().Where(c => cuentas.Contains(c.EntraObjectId))
            .ToDictionaryAsync(c => c.EntraObjectId!.Value, c => $"{c.Codigo} · {c.NombreCompleto}", cancellationToken);

        return Ok(detenidos.Select(d => new ElementoDetenidoDto(
            d.Lista, d.SpItemId, d.CreadoPor, nombres.GetValueOrDefault(d.CreadoPor), d.DetenidoEn,
            ediciones[d.Id].Select(e => new EdicionAjenaDto(e.Version, e.EditadoPor, nombres.GetValueOrDefault(e.EditadoPor), e.EditadoEn)).ToList(),
            d.Version, d.Motivo.ToString(), d.Error)).ToList());
    }

    /// <summary>
    /// Marca como revisadas las ediciones ajenas que se ven en la lista (o, si falló al guardarse, pide
    /// reintentarlo). El siguiente ciclo de sincronización procesa el estado actual del elemento; si entre
    /// tanto hay otra edición ajena, o vuelve a fallar, se vuelve a detener.
    /// </summary>
    [HttpPost("{lista}/{itemId:int}/liberar")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Liberar(string lista, int itemId, [FromBody] LiberarElementoDto dto, CancellationToken cancellationToken)
    {
        var detenido = await db.ElementosDetenidosSharePoint
            .FirstOrDefaultAsync(d => d.Lista == lista && d.SpItemId == itemId && d.LiberadoEn == null, cancellationToken);
        if (detenido is null)
        {
            return Problemas.Crear(HttpContext, StatusCodes.Status404NotFound, "No encontrado", "El elemento no está detenido.");
        }
        db.Entry(detenido).Property(d => d.Version).OriginalValue = dto.Version;

        var ahora = reloj.GetUtcNow().UtcDateTime;
        Guid? usuarioId = Guid.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var id) ? id : null;
        var comentario = dto.Comentario!.Trim();
        detenido.LiberadoEn = ahora;
        detenido.LiberadoPorUsuarioId = usuarioId;
        detenido.ComentarioLiberacion = comentario;

        // La liberación y su auditoría, en el mismo SaveChanges.
        auditoria.Registrar(AccionesAuditoria.ElementoSharePointLiberado, true, usuarioId, detenido.Lista, detenido.SpItemId.ToString(),
            new { lista = detenido.Lista, spItemId = detenido.SpItemId, comentario, motivo = detenido.Motivo.ToString(), hastaVersion = detenido.UltimaVersionAjena });
        await db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }
}
