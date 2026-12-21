using System.Security.Claims;
using System.Security.Cryptography;
using LogisticaBackend.Auth;
using LogisticaBackend.Configuration;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Domain.Services;
using LogisticaBackend.DTOs;
using LogisticaBackend.Interfaces;
using LogisticaBackend.Middleware;
using LogisticaBackend.Services;
using LogisticaBackend.Services.CargaOficina;
using LogisticaBackend.Services.Idempotencia;
using LogisticaBackend.Services.LecturaSoportes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LogisticaBackend.Controllers;

/// <summary>
/// La oficina carga los soportes que el conductor le mandó por WhatsApp, por correo o en papel. Un soporte cargado
/// por la oficina no es un atajo: entra al mismo almacén (tipo real, tope de tamaño y de megapixeles, nombre por
/// SHA-256), con el mismo snapshot, a la misma cola de lectura (QR de la DIAN, Azure) y a las mismas alertas, y
/// se compara con todas las fotos del sistema para los duplicados. Quien lo carga no puede aceptarlo.
/// </summary>
[ApiController]
[Produces("application/json")]
public class CargaSoportesController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IAlmacenArchivos _almacen;
    private readonly IAuditoriaService _auditoria;
    private readonly TimeProvider _reloj;
    private readonly IReevaluadorAlertas _alertas;
    private readonly AperturaImagenes _aperturas;
    private readonly ImagenesOptions _imagenes;
    private readonly AlmacenOptions _opcionesAlmacen;
    private readonly ILogger<CargaSoportesController> _log;

    public CargaSoportesController(AppDbContext db, IAlmacenArchivos almacen, IAuditoriaService auditoria, TimeProvider reloj,
        IReevaluadorAlertas alertas, AperturaImagenes aperturas, IOptions<ImagenesOptions> imagenes, IOptions<AlmacenOptions> opcionesAlmacen,
        ILogger<CargaSoportesController> log)
    {
        _db = db;
        _almacen = almacen;
        _auditoria = auditoria;
        _reloj = reloj;
        _alertas = alertas;
        _aperturas = aperturas;
        _imagenes = imagenes.Value;
        _opcionesAlmacen = opcionesAlmacen.Value;
        _log = log;
    }

    public const string MensajeViajeCerrado = "El viaje ya fue aprobado y no recibe más soportes.";

    public const string MensajeViajeConPlanilla =
        "Este viaje se liquida con la planilla. Para cargar soportes, primero cámbielo a liquidación con soportes.";

    /// <summary>
    /// Carga un soporte con una o varias imágenes (frente y respaldo) o un PDF escaneado. Solo Revisor y
    /// Administrador, con su propio límite de peticiones y el encabezado <c>Idempotency-Key</c>: el mismo envío
    /// no crea dos soportes.
    /// </summary>
    [HttpPost("api/viajes/{viajeId:int}/soportes")]
    [Authorize(Policy = Politicas.PuedeRevisar)]
    [Idempotente]
    [EnableRateLimiting(LimitesPeticiones.PoliticaCargaSoportes)]
    [RequestSizeLimit(CargaSoportes.TamanoMaximoEnvio)]
    [RequestFormLimits(MultipartBodyLengthLimit = CargaSoportes.TamanoMaximoEnvio)]
    [Consumes("multipart/form-data")]
    [ProducesResponseType(typeof(SoporteDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status415UnsupportedMediaType)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Cargar(int viajeId, [FromForm] CargaSoporteForm datos, [FromForm] List<IFormFile>? archivos,
        CancellationToken cancellationToken)
    {
        // 1. Los archivos, antes de tomar nada: tipo real, tamaño y megapixeles (H31). Nada de esto toca la base.
        var (leidos, problema) = await LeerArchivosAsync(archivos ?? [], cancellationToken);
        if (problema is not null) return problema;

        // 2. El hash perceptual (A05) también afuera: abrir una foto no debe hacerse con el viaje tomado.
        var phash = new Dictionary<string, long>();
        foreach (var a in leidos.Where(a => HashPerceptual.EsImagen(a.Tipo.ContentType)))
        {
            if (!phash.ContainsKey(a.Sha256) && await HashAsync(a, cancellationToken) is { } h) phash[a.Sha256] = h;
        }

        // 3. Con el conductor y el viaje tomados (orden único): estado del viaje, almacén, soporte y alertas en una
        // sola transacción (la de la clave de idempotencia).
        Soporte? soporte = null;
        await _alertas.EnTransaccionAsync(viajeId, async () =>
        {
            var viaje = await _db.Viajes.Include(v => v.Conductor).FirstOrDefaultAsync(v => v.Id == viajeId, cancellationToken);
            if (viaje is null)
            {
                problema = Problemas.Crear(HttpContext, StatusCodes.Status404NotFound, "No encontrado", "El viaje no existe.");
                return false;
            }
            if (viaje.Estado is not (EstadoViaje.Abierto or EstadoViaje.EnRevision))
            {
                problema = Problemas.Crear(HttpContext, StatusCodes.Status409Conflict, "Viaje ya aprobado", MensajeViajeCerrado);
                return false;
            }
            if (viaje.ModoLiquidacion != ModoLiquidacion.Soportes)
            {
                problema = Problemas.Crear(HttpContext, StatusCodes.Status409Conflict, "Viaje con planilla", MensajeViajeConPlanilla);
                return false;
            }

            var guardados = new List<(LeidoCarga Leido, ArchivoAlmacenado Archivo)>();
            foreach (var leido in leidos)
            {
                await using var contenido = new MemoryStream(leido.Bytes, writable: false);
                // El almacén vuelve a revisar el tipo, el tamaño y los megapixeles; guarda con el SHA-256 como nombre.
                guardados.Add((leido, await _almacen.GuardarAsync(viaje.Conductor!.Codigo, viaje.Id, contenido, cancellationToken)));
            }

            var ahora = _reloj.GetUtcNow().UtcDateTime;
            soporte = new Soporte
            {
                ViajeId = viaje.Id,
                SpItemId = null,
                Origen = OrigenSoporte.CargadoPorOficina,
                CanalRecepcion = Enum.Parse<CanalRecepcion>(datos.Canal!),
                CargadoPorUsuarioId = IdActual(),
                CargadoEn = ahora,
                NotaCarga = CargaSoportes.Texto(datos.Nota, 300),
                FechaAproximada = datos.FechaAproximada,
                Tipo = Enum.Parse<TipoSoporte>(datos.Tipo!),
                ValorConductor = CalculadoraLiquidacion.Redondear(datos.ValorDeclarado!.Value),
                CategoriaConductor = CargaSoportes.Texto(datos.Categoria, 60)?.ToUpperInvariant(),
                NombreVendedor = CargaSoportes.Texto(datos.NombreVendedor, 150),
                DocumentoVendedor = CargaSoportes.Texto(datos.DocumentoVendedor, 30),
                CelularVendedor = CargaSoportes.Texto(datos.CelularVendedor, 20),
                // Las fotos de WhatsApp llegan sin EXIF: no hay hora de captura, y no se inventa.
                CapturadoEn = null,
                RecibidoEn = ahora,
                Estado = EstadoSoporte.Recibido,
            };
            soporte.SnapshotOriginal = CargaSoportes.Snapshot(soporte, guardados.Select(g => (g.Leido.Nombre, g.Archivo.Sha256)));
            foreach (var (leido, archivo) in guardados.DistinctBy(g => g.Archivo.Sha256))
            {
                soporte.Archivos.Add(new SoporteArchivo
                {
                    NombreArchivo = leido.Nombre,
                    ContentType = archivo.ContentType,
                    TamanoBytes = archivo.TamanoBytes,
                    Sha256 = archivo.Sha256,
                    RutaAlmacen = archivo.RutaRelativa,
                    RecibidoEn = ahora,
                    PHash = phash.TryGetValue(archivo.Sha256, out var h) ? h : null,
                });
            }
            _db.Soportes.Add(soporte);
            viaje.ActualizadoEn = ahora;
            await _db.SaveChangesAsync(cancellationToken);

            // El resumen del perfil del conductor cambia (los soportes de la oficina van ahí).
            Outbox.Encolar(_db, viaje.ConductorId, "SoporteCargadoPorOficina", ahora);
            _auditoria.Registrar(AccionesAuditoria.SoporteCargadoPorOficina, true, IdActual(), "Soporte", soporte.Id.ToString(),
                new
                {
                    soporte.ViajeId, canal = soporte.CanalRecepcion.ToString(), tipo = soporte.Tipo.ToString(), valorDeclarado = soporte.ValorConductor,
                    soporte.FechaAproximada, archivos = guardados.Select(g => new { g.Archivo.Sha256, g.Archivo.ContentType, g.Archivo.TamanoBytes }),
                });
            await _db.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
        if (problema is not null) return problema;

        var s = await _db.Soportes.AsNoTracking().Include(x => x.Archivos).FirstAsync(x => x.Id == soporte!.Id, cancellationToken);
        var dto = SoportesController.ADto(s, await SoportesController.NombresAsync(_db, [s.CargadoPorUsuarioId], cancellationToken),
            await SoportesController.MarcasAsync(_db, [s.Id], cancellationToken), IdActual(), User.IsInRole(Roles.Administrador));
        return StatusCode(StatusCodes.Status201Created, dto);
    }

    /// <summary>Un archivo ya leído y revisado. El nombre es solo para mostrar: en el almacén se guarda con su SHA-256.</summary>
    private sealed record LeidoCarga(string Nombre, byte[] Bytes, TipoArchivo Tipo, string Sha256);

    private async Task<(List<LeidoCarga> Leidos, IActionResult? Problema)> LeerArchivosAsync(List<IFormFile> archivos, CancellationToken ct)
    {
        if (archivos.Count == 0) return ([], Campo("archivos", "Agregue al menos una foto o un PDF del soporte."));
        if (archivos.Count > CargaSoportes.MaximoArchivos)
            return ([], Campo("archivos", $"Un soporte puede tener hasta {CargaSoportes.MaximoArchivos} archivos (por ejemplo, el frente y el respaldo)."));

        var tope = _opcionesAlmacen.TamanoMaximoBytes;
        var leidos = new List<LeidoCarga>();
        foreach (var archivo in archivos)
        {
            if (archivo.Length == 0) return ([], Campo("archivos", "Uno de los archivos está vacío."));
            if (archivo.Length > tope)
            {
                return ([], Problemas.Crear(HttpContext, StatusCodes.Status413PayloadTooLarge, "Archivo demasiado grande",
                    $"Cada archivo puede pesar hasta {tope / (1024 * 1024)} MB."));
            }
            using var memoria = new MemoryStream((int)archivo.Length);
            await archivo.CopyToAsync(memoria, ct);
            var bytes = memoria.ToArray();

            // El tipo sale de los bytes, nunca de la extensión ni del Content-Type que mande el navegador.
            var tipo = DetectorTipoArchivo.Detectar(bytes.AsSpan(0, Math.Min(bytes.Length, DetectorTipoArchivo.BytesNecesarios)));
            if (tipo is null || !CargaSoportes.TiposPermitidos.Contains(tipo.ContentType))
            {
                return ([], Problemas.Crear(HttpContext, StatusCodes.Status415UnsupportedMediaType, "Archivo no admitido", CargaSoportes.MensajeTipoNoPermitido));
            }
            // H31: con el encabezado basta para descartar una imagen con demasiados megapixeles, sin decodificarla.
            if (ImagenSegura.PasaDelTope(bytes, _imagenes))
            {
                return ([], Problemas.Crear(HttpContext, StatusCodes.Status422UnprocessableEntity, "Imagen demasiado grande",
                    "La imagen es demasiado grande. Use una foto con menos resolución."));
            }
            var nombre = CargaSoportes.Texto(Path.GetFileName(archivo.FileName), 255) is { } n ? MapeoNombre(n) : $"soporte.{tipo.Extension}";
            leidos.Add(new LeidoCarga(nombre, bytes, tipo, Convert.ToHexStringLower(SHA256.HashData(bytes))));
        }
        return (leidos, null);
    }

    /// <summary>Sin caracteres de control en el nombre que se muestra.</summary>
    private static string MapeoNombre(string nombre) => SharePoint.MapeoSharePoint.QuitarControles(nombre) is { Length: > 0 } limpio ? limpio : "soporte";

    private async Task<long?> HashAsync(LeidoCarga archivo, CancellationToken ct)
    {
        try
        {
            // El intento se cuenta antes de abrirla (H31), como en la ingesta.
            return await _aperturas.AbrirAsync(archivo.Sha256, () => Task.FromResult(HashPerceptual.Calcular(archivo.Bytes, _imagenes)), ct);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            // Sin hash el soporte entra igual: el lector vuelve a intentar abrir la foto y, si no puede, deja la alerta.
            _log.LogWarning(ex, "No se pudo calcular el hash perceptual de {Sha256}.", archivo.Sha256);
            return null;
        }
    }

    private ObjectResult Campo(string campo, string mensaje) =>
        Problemas.Validacion(HttpContext, new Dictionary<string, string[]> { [campo] = [mensaje] });

    private Guid? IdActual() => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
}
