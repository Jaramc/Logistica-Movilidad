using LogisticaBackend.Auth;
using LogisticaBackend.DTOs;
using LogisticaBackend.Middleware;
using LogisticaBackend.Services.Movi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using System.Security.Claims;

namespace LogisticaBackend.Controllers;

/// <summary>
/// Movi, el asistente del panel. El modelo (Claude o Gemini) se llama solo desde aquí: la clave nunca llega al
/// navegador. Movi consulta con los permisos de la persona y las acciones solo las prepara como tarjetas.
/// </summary>
[ApiController]
[Route("api/movi")]
[Produces("application/json")]
public class MoviController : ControllerBase
{
    private readonly MoviService _movi;
    private readonly CupoMovi _cupo;
    private readonly ILogger<MoviController> _log;

    public MoviController(MoviService movi, CupoMovi cupo, ILogger<MoviController> log)
    {
        _movi = movi;
        _cupo = cupo;
        _log = log;
    }

    [HttpGet("estado")]
    [Authorize(Policy = Politicas.PuedeLeer)]
    [ProducesResponseType(typeof(EstadoMoviDto), StatusCodes.Status200OK)]
    public IActionResult Estado() => Ok(new EstadoMoviDto(_movi.Disponible));

    [HttpPost("mensajes")]
    [Authorize(Policy = Politicas.PuedeLeer)]
    [EnableRateLimiting(LimitesPeticiones.PoliticaMovi)]
    [ProducesResponseType(typeof(RespuestaMoviDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Conversar([FromBody] ConversacionMoviDto dto, CancellationToken cancellationToken)
    {
        if (!_movi.Disponible)
        {
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Movi no está disponible",
                detail: "El asistente no está configurado en este servidor. El resto del panel funciona normalmente.");
        }
        var persona = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
        switch (_cupo.IntentarConsumir(persona))
        {
            case ResultadoCupo.AgotadoPersona:
                return Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "Movi llegó a su límite de hoy",
                    detail: "Ya hizo todas las preguntas a Movi que se permiten por día. Mañana puede seguir; el resto del panel funciona normalmente.");
            case ResultadoCupo.AgotadoPanel:
                return Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "Movi llegó al límite de hoy",
                    detail: "Movi ya respondió todas las preguntas que se permiten por día en el panel. Mañana vuelve a estar disponible.");
        }
        try
        {
            var r = await _movi.ConversarAsync(dto.Mensajes.Select(m => new MensajeMovi(m.Rol, m.Texto.Trim())).ToList(), cancellationToken);
            return Ok(new RespuestaMoviDto(r.Texto,
                r.Tarjetas.Select(t => new TarjetaMoviDto(t.Id, t.Titulo, t.Detalle, t.Metodo, t.Ruta, t.Cuerpo, t.Idempotente)).ToList()));
        }
        catch (ModeloMoviException ex)
        {
            _log.LogWarning(ex, "Movi no pudo responder.");
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Movi no pudo responder",
                detail: "El asistente no respondió a tiempo. Intente de nuevo en un momento.");
        }
    }
}
