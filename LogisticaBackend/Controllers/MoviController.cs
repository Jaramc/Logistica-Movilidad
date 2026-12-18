using LogisticaBackend.Auth;
using LogisticaBackend.DTOs;
using LogisticaBackend.Middleware;
using LogisticaBackend.Services.Movi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace LogisticaBackend.Controllers;

/// <summary>
/// Movi, el asistente del panel. El modelo (Gemini) se llama solo desde aquí: la clave nunca llega al
/// navegador. Movi consulta con los permisos de la persona y las acciones solo las prepara como tarjetas.
/// </summary>
[ApiController]
[Route("api/movi")]
[Produces("application/json")]
public class MoviController : ControllerBase
{
    private readonly MoviService _movi;
    private readonly ILogger<MoviController> _log;

    public MoviController(MoviService movi, ILogger<MoviController> log)
    {
        _movi = movi;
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
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Conversar([FromBody] ConversacionMoviDto dto, CancellationToken cancellationToken)
    {
        if (!_movi.Disponible)
        {
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Movi no está disponible",
                detail: "El asistente no está configurado en este servidor. El resto del panel funciona normalmente.");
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
