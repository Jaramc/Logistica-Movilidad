using LogisticaBackend.Auth;
using System.Text.Json;
using LogisticaBackend.Configuration;
using LogisticaBackend.Data;
using LogisticaBackend.Services;
using LogisticaBackend.Services.Expedientes;
using LogisticaBackend.SharePoint;
using LogisticaBackend.SharePoint.Sincronizacion;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace LogisticaBackend.E2E;

public sealed record PeticionReinicioE2E(string? Semilla);

public sealed record PeticionRelojE2E(TimeSpan? Avanzar, TimeSpan? Desfase);

public sealed record EstadoRelojE2E(DateTimeOffset Ahora, TimeSpan Desfase);

/// <param name="Autor">Id de objeto de Entra con el que se crea o edita (createdBy / lastModifiedBy).</param>
public sealed record PeticionElementoE2E(Guid Autor, Dictionary<string, JsonElement>? Campos);

/// <param name="Archivo">Nombre de un archivo del catálogo E2E (GET /api/_e2e/archivos).</param>
/// <param name="Base64">Contenido arbitrario (archivos maliciosos de las pruebas de ataque).</param>
public sealed record PeticionAdjuntoE2E(string Nombre, string? Archivo, string? Base64, Guid? Autor);

public sealed record ElementoSitioE2E(int Id, Guid Autor, IReadOnlyDictionary<string, object?> Campos, IReadOnlyList<string> Adjuntos);

/// <summary>
/// Controlador de soporte de las pruebas de punta a punta. Solo se descubre con
/// ASPNETCORE_ENVIRONMENT=E2E (ver <see cref="EntornoE2E"/>), exige el encabezado con el secreto
/// (si no, 404) y no aparece en el OpenAPI. Permite reiniciar y sembrar la base, actuar "como
/// conductor" sobre el falso de SharePoint, correr las tareas en segundo plano y mover el reloj.
/// </summary>
[ApiController]
[Route("api/_e2e")]
[AllowAnonymous]
[DisableRateLimiting]
[SoloEntornoE2E]
[ServiceFilter(typeof(FiltroSecretoE2E), Order = int.MinValue)]
[ApiExplorerSettings(IgnoreApi = true)]
[ErroresSitioE2E]
public sealed class SoporteE2EController(
    AppDbContext db,
    SitioViajesFalso sitio,
    RelojE2E reloj,
    CatalogoArchivosE2E catalogo,
    IOptions<AlmacenOptions> almacen,
    IHostEnvironment entorno,
    ILogger<SoporteE2EController> log) : ControllerBase
{
    private static readonly SemaphoreSlim Reinicio = new(1, 1);

    // ---------- Base de datos ----------

    /// <summary>Borra la base, la vuelve a migrar, vacía el almacén y el sitio, pone el reloj en cero y siembra.</summary>
    [HttpPost("reiniciar")]
    public async Task<ActionResult<SemillaE2E>> Reiniciar([FromBody] PeticionReinicioE2E? peticion, CancellationToken ct)
    {
        var semilla = peticion?.Semilla ?? SembradorE2E.SemillaMinima;
        if (semilla is not (SembradorE2E.SemillaMinima or SembradorE2E.SemillaVacia))
        {
            return Problem(statusCode: 400, title: "Semilla desconocida", detail: "Use 'minima' o 'vacia'.");
        }

        await Reinicio.WaitAsync(ct);
        try
        {
            reloj.Desfase = TimeSpan.Zero;
            sitio.Reiniciar();
            VaciarAlmacen();
            await RecrearBaseAsync(ct);
            HttpContext.RequestServices.GetRequiredService<CacheSesiones>().Limpiar();

            await using var scope = HttpContext.RequestServices.CreateAsyncScope();
            await InicializadorBaseDatos.InicializarAsync(scope.ServiceProvider, ct);
            var resultado = await SembradorE2E.SembrarAsync(scope.ServiceProvider, semilla, ct);
            if (semilla == SembradorE2E.SemillaMinima)
            {
                // Publica las placas y los perfiles en el falso de SharePoint, como el primer ciclo real.
                await scope.ServiceProvider.GetRequiredService<SincronizadorSharePoint>().EjecutarCicloAsync(ct);
            }
            log.LogInformation("E2E: base reiniciada con la semilla {Semilla}.", semilla);
            return Ok(resultado);
        }
        finally
        {
            Reinicio.Release();
        }
    }

    private async Task RecrearBaseAsync(CancellationToken ct)
    {
        var cadena = new NpgsqlConnectionStringBuilder(db.Database.GetConnectionString());
        var nombre = cadena.Database!; // VerificarArranque ya exigió ^[a-z0-9_]+_e2e$ y host local
        NpgsqlConnection.ClearAllPools();
        var mantenimiento = new NpgsqlConnectionStringBuilder(cadena.ConnectionString) { Database = "postgres", Pooling = false };
        await using (var conexion = new NpgsqlConnection(mantenimiento.ConnectionString))
        {
            await conexion.OpenAsync(ct);
            await using var comando = conexion.CreateCommand();
            comando.CommandText = $"DROP DATABASE IF EXISTS \"{nombre}\" WITH (FORCE)";
            await comando.ExecuteNonQueryAsync(ct);
        }
        await db.Database.MigrateAsync(ct);
    }

    private void VaciarAlmacen()
    {
        var ruta = almacen.Value.RutaEfectiva(entorno);
        if (!Directory.Exists(ruta)) return;
        foreach (var carpeta in Directory.EnumerateDirectories(ruta)) Directory.Delete(carpeta, recursive: true);
        foreach (var archivo in Directory.EnumerateFiles(ruta)) System.IO.File.Delete(archivo);
    }

    // ---------- Tareas en segundo plano ----------

    [HttpPost("sincronizar")]
    public async Task<IActionResult> Sincronizar([FromServices] SincronizadorSharePoint sincronizador, CancellationToken ct) =>
        Ok(await sincronizador.EjecutarCicloAsync(ct));

    [HttpPost("tarea-diaria")]
    public async Task<IActionResult> TareaDiaria([FromServices] TareaAlertasDiaria tarea, CancellationToken ct) =>
        Ok(new { viajesReevaluados = await tarea.EjecutarAsync(ct) });

    [HttpPost("expedientes-pendientes")]
    public async Task<IActionResult> ExpedientesPendientes([FromServices] IExpedienteService expedientes, CancellationToken ct) =>
        Ok(new { generados = await expedientes.GenerarPendientesAsync(ct) });

    // ---------- Reloj ----------

    [HttpGet("reloj")]
    public EstadoRelojE2E Reloj() => new(reloj.GetUtcNow(), reloj.Desfase);

    /// <summary>Avanza el reloj (<c>avanzar</c>, p. ej. "31.00:00:00") o fija el desfase total. Vence las sesiones abiertas.</summary>
    [HttpPost("reloj")]
    public ActionResult<EstadoRelojE2E> MoverReloj([FromBody] PeticionRelojE2E peticion)
    {
        if (peticion.Desfase is { } desfase) reloj.Desfase = desfase;
        if (peticion.Avanzar is { } avance) reloj.Desfase += avance;
        return Reloj();
    }

    // ---------- OpenAPI ----------

    /// <summary>
    /// El documento OpenAPI de la API (Swashbuckle), que fuera de Development no se publica. Lo usan
    /// las pruebas que recorren todos los endpoints (sesión a medias, matriz de permisos, fuzz).
    /// </summary>
    [HttpGet("openapi")]
    public async Task<IActionResult> OpenApi([FromServices] Swashbuckle.AspNetCore.Swagger.ISwaggerProvider swagger)
    {
        var documento = swagger.GetSwagger("v1");
        var json = await Microsoft.OpenApi.OpenApiSerializableExtensions.SerializeAsJsonAsync(documento, Microsoft.OpenApi.OpenApiSpecVersion.OpenApi3_0);
        return Content(json, "application/json");
    }

    // ---------- Archivos de prueba ----------

    [HttpGet("archivos")]
    public IActionResult Archivos() =>
        Ok(catalogo.Todos.OrderBy(a => a.Nombre, StringComparer.Ordinal)
            .Select(a => new { a.Nombre, a.ContentType, a.Sha256, bytes = a.Contenido.Length, tieneLectura = a.Lectura is not null }));

    [HttpGet("archivos/{nombre}")]
    public IActionResult Archivo(string nombre) =>
        catalogo.PorNombre(nombre) is { } archivo ? File(archivo.Contenido, archivo.ContentType, archivo.Nombre) : NotFound();

    // ---------- El conductor, sobre el falso de SharePoint ----------

    /// <summary>Crea un elemento como si lo hubiera creado <c>autor</c> desde la app (perfil, viaje, soporte, reporte).</summary>
    [HttpPost("sitio/{lista}")]
    public IActionResult CrearElemento(ListaSitio lista, [FromBody] PeticionElementoE2E peticion)
    {
        var id = sitio.CrearComo(peticion.Autor, lista, Campos(peticion.Campos));
        return Ok(new { id });
    }

    /// <summary>Edita campos (marcar Listo, enviar a revisión…). <c>autor</c> puede ser alguien distinto de quien lo creó.</summary>
    [HttpPatch("sitio/{lista}/{id:int}")]
    public IActionResult EditarElemento(ListaSitio lista, int id, [FromBody] PeticionElementoE2E peticion)
    {
        sitio.EditarComo(lista, id, Campos(peticion.Campos), peticion.Autor);
        return Ok(Elemento(lista, id));
    }

    [HttpPost("sitio/{lista}/{id:int}/adjuntos")]
    [RequestSizeLimit(40 * 1024 * 1024)] // archivos de 20 MB en Base64 (bloque 7)
    public IActionResult Adjuntar(ListaSitio lista, int id, [FromBody] PeticionAdjuntoE2E peticion)
    {
        byte[] contenido;
        if (peticion.Archivo is not null)
        {
            if (catalogo.PorNombre(peticion.Archivo) is not { } archivo)
            {
                return Problem(statusCode: 400, title: "Archivo desconocido", detail: "Pida la lista en GET /api/_e2e/archivos.");
            }
            contenido = archivo.Contenido;
        }
        else if (peticion.Base64 is not null)
        {
            contenido = Convert.FromBase64String(peticion.Base64);
        }
        else
        {
            return Problem(statusCode: 400, title: "Falta el archivo", detail: "Envíe 'archivo' o 'base64'.");
        }
        sitio.Adjuntar(lista, id, peticion.Nombre, contenido, peticion.Autor);
        return Ok(Elemento(lista, id));
    }

    /// <summary>El elemento tal como lo ve el conductor (también lo que publicó el backend).</summary>
    [HttpGet("sitio/{lista}/{id:int}")]
    public IActionResult LeerElemento(ListaSitio lista, int id) => Ok(Elemento(lista, id));

    [HttpGet("sitio/placas")]
    public async Task<IActionResult> Placas(CancellationToken ct) => Ok(await sitio.ListarPlacasAsync(ct));

    /// <summary>Escrituras del backend en el sitio, en orden (para comprobar qué se publicó).</summary>
    [HttpGet("sitio/escrituras")]
    public IActionResult Escrituras() =>
        Ok(sitio.Escrituras.Select(e => new { lista = e.Lista.ToString(), e.Id, e.Campos }));

    private ElementoSitioE2E Elemento(ListaSitio lista, int id) => new(
        id, sitio.Autor(lista, id), sitio.Campos(lista, id),
        sitio.ListarAdjuntosAsync(lista, id).GetAwaiter().GetResult().Select(a => a.Nombre).ToList());

    private static Dictionary<string, object?> Campos(Dictionary<string, JsonElement>? campos) =>
        (campos ?? []).ToDictionary(c => c.Key, c => (object?)c.Value, StringComparer.Ordinal);
}

/// <summary>Errores del falso de SharePoint y Base64 inválido: respuesta clara para la prueba, nunca 500.</summary>
internal sealed class ErroresSitioE2EAttribute : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        var (status, detalle) = context.Exception switch
        {
            SitioViajesException ex => (ex.CodigoHttp is >= 400 and < 500 ? ex.CodigoHttp.Value : 400, ex.Message),
            FormatException => (400, "Base64 no válido."),
            _ => (0, null),
        };
        if (status == 0) return;
        context.Result = new ObjectResult(new ProblemDetails { Status = status, Title = "Falso de SharePoint (E2E)", Detail = detalle })
        {
            StatusCode = status,
        };
        context.ExceptionHandled = true;
    }
}
