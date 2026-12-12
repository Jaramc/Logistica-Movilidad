using System.Security.Cryptography;
using LogisticaBackend.Auth;
using LogisticaBackend.Configuration;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.DTOs;
using LogisticaBackend.Middleware;
using LogisticaBackend.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LogisticaBackend.Controllers;

/// <summary>
/// Foto de perfil. La ve cualquier usuario del panel; solo la sube su dueño. La quita su dueño o un Administrador.
/// </summary>
[ApiController]
[Route("api/usuarios/{id:guid}/foto")]
[Authorize(Policy = Politicas.PuedeLeer)]
public class FotosPerfilController(AppDbContext db, UserManager<Usuario> usuarios, AlmacenFotosPerfil almacen,
    AperturaImagenes aperturas, IOptions<ImagenesOptions> topes, IAuditoriaService auditoria, ILogger<FotosPerfilController> logger) : ControllerBase
{
    [HttpGet]
    [CachePrivada]
    [ProducesResponseType(typeof(FileStreamResult), StatusCodes.Status200OK, FotoPerfil.ContentType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Ver(Guid id, CancellationToken cancellationToken)
    {
        var nombre = await db.Users.Where(u => u.Id == id).Select(u => u.Foto).FirstOrDefaultAsync(cancellationToken);
        var foto = nombre is null ? null : almacen.Abrir(nombre);
        return foto is null
            ? Problem(statusCode: StatusCodes.Status404NotFound, title: "No encontrado", detail: "El usuario no tiene foto.")
            : File(foto, FotoPerfil.ContentType);
    }

    /// <summary>Sube o cambia la foto propia. Ni un Administrador puede subirla por otro.</summary>
    [HttpPut]
    [EnableRateLimiting(LimitesPeticiones.PoliticaFoto)]
    [RequestSizeLimit(FotoPerfil.TamanoMaximoCuerpo)]
    [RequestFormLimits(MultipartBodyLengthLimit = FotoPerfil.TamanoMaximoCuerpo)]
    [Consumes("multipart/form-data")]
    [Produces("application/json")]
    [ProducesResponseType(typeof(FotoPerfilDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status415UnsupportedMediaType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Subir(Guid id, IFormFile? archivo, CancellationToken cancellationToken)
    {
        if (id != IdActual()) return Prohibido("Solo puede cambiar su propia foto.");
        if (archivo is null || archivo.Length == 0) return NoAdmitida(StatusCodes.Status422UnprocessableEntity, "Elija una foto.");
        if (archivo.Length > FotoPerfil.TamanoMaximoBytes) return NoAdmitida(StatusCodes.Status413PayloadTooLarge, "La foto supera los 2 MB.");

        using var memoria = new MemoryStream((int)archivo.Length);
        await archivo.CopyToAsync(memoria, cancellationToken);
        var contenido = memoria.ToArray();
        if (!FotoPerfil.EsFormatoAdmitido(contenido))
        {
            return NoAdmitida(StatusCodes.Status415UnsupportedMediaType, "La foto debe ser JPEG, PNG o WebP.");
        }
        // H31: con el encabezado basta para descartar una imagen enorme, antes de decodificarla.
        if (ImagenSegura.PasaDelTope(contenido, topes.Value))
        {
            return NoAdmitida(StatusCodes.Status422UnprocessableEntity, "La imagen es demasiado grande.");
        }

        byte[]? foto;
        try
        {
            // Una sola imagen abierta a la vez en todo el backend, con los intentos contados.
            foto = await aperturas.AbrirAsync(Convert.ToHexStringLower(SHA256.HashData(contenido)),
                () => Task.FromResult(FotoPerfil.Recodificar(contenido, topes.Value)), cancellationToken);
        }
        catch (ImagenAgotadaException)
        {
            foto = null;
        }
        if (foto is null) return NoAdmitida(StatusCodes.Status422UnprocessableEntity, "No se pudo abrir la imagen.");

        var nombre = await almacen.GuardarAsync(foto, cancellationToken);
        try
        {
            await GuardarAsync(id, nombre, AccionesAuditoria.FotoPerfilCambiada, cancellationToken);
        }
        catch
        {
            BorrarArchivo(nombre);
            throw;
        }
        return Ok(new FotoPerfilDto(nombre));
    }

    /// <summary>Quita la foto propia; un Administrador, la de cualquiera.</summary>
    [HttpDelete]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Quitar(Guid id, CancellationToken cancellationToken)
    {
        if (id != IdActual() && !User.IsInRole(Roles.Administrador)) return Prohibido("Solo puede quitar su propia foto.");
        return await GuardarAsync(id, null, AccionesAuditoria.FotoPerfilQuitada, cancellationToken)
            ? NoContent()
            : Problem(statusCode: StatusCodes.Status404NotFound, title: "No encontrado", detail: "El usuario no tiene foto.");
    }

    /// <summary>Cambia la foto y deja el registro en la misma transacción; al confirmar, borra el archivo anterior.</summary>
    private async Task<bool> GuardarAsync(Guid id, string? nombre, string accion, CancellationToken ct)
    {
        await using var transaccion = await db.Database.BeginTransactionAsync(ct);
        string? anterior;
        int cambiados;
        do
        {
            var usuario = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, ct);
            anterior = usuario?.Foto;
            if (usuario is null || (nombre is null && anterior is null)) return false;
            // Solo si la foto sigue siendo la que se leyó: con dos cambios a la vez, el segundo vuelve a leer y ninguna
            // queda huérfana. Con el sello nuevo, un guardado de Identity que venía en camino falla en vez de pisarla.
            var (leida, sello) = (anterior, Guid.NewGuid().ToString());
            cambiados = await db.Users.Where(u => u.Id == id && u.Foto == leida)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.Foto, nombre).SetProperty(x => x.ConcurrencyStamp, sello), ct);
        }
        while (cambiados == 0);
        auditoria.Registrar(accion, true, IdActual(), "Usuario", id.ToString());
        await db.SaveChangesAsync(ct);
        await transaccion.CommitAsync(ct);
        if (anterior is not null) BorrarArchivo(anterior);
        return true;
    }

    /// <summary>El cambio ya quedó guardado: si el archivo no se puede borrar, se registra y se sigue.</summary>
    private void BorrarArchivo(string nombre)
    {
        try
        {
            almacen.Borrar(nombre);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "No se pudo borrar una foto de perfil que ya no se usa.");
        }
    }

    private Guid? IdActual() => Guid.TryParse(usuarios.GetUserId(User), out var id) ? id : null;

    private ObjectResult Prohibido(string detalle) => Problem(statusCode: StatusCodes.Status403Forbidden, title: "Sin permiso", detail: detalle);

    private ObjectResult NoAdmitida(int estado, string detalle) => Problem(statusCode: estado, title: "Foto no admitida", detail: detalle);
}
