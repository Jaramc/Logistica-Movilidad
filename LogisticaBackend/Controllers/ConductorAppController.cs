using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using LogisticaBackend.Auth;
using LogisticaBackend.Configuration;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Domain.Services;
using LogisticaBackend.DTOs;
using LogisticaBackend.Interfaces;
using LogisticaBackend.Middleware;
using LogisticaBackend.Services;
using LogisticaBackend.Services.Idempotencia;
using LogisticaBackend.SharePoint.Sincronizacion;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace LogisticaBackend.Controllers;

/// <summary>
/// API de la app web del conductor. <b>Regla de oro:</b> el conductor sale siempre de la sesión
/// (<see cref="ClaimsSeguridad.ConductorId"/>), nunca del cuerpo, la ruta ni la consulta. Un viaje, soporte o reporte
/// de otro conductor responde 404, igual que uno que no existe, para no revelar que existe.
/// <para>
/// Lo que entra por aquí sigue las mismas reglas que lo que llega de la app de SharePoint: un viaje abierto por
/// conductor y por placa, los soportes al mismo almacén (tipo real, tope de tamaño y megapixeles, SHA-256), al mismo
/// lector (QR de la DIAN, Azure, hash perceptual, duplicados contra todo el sistema) y al mismo motor de alertas. La
/// foto se guarda tal cual llega, con su EXIF. Un soporte enviado no se edita ni se borra (antifraude): si el conductor
/// se equivocó, manda una nota o una novedad y la oficina lo rechaza.
/// </para>
/// </summary>
[ApiController]
[Route("api/conductor")]
[Authorize(Policy = Politicas.SoloConductor)]
[RequiereConsentimiento]
[Produces("application/json")]
public class ConductorAppController : ControllerBase
{
    public const string MensajeNoEncontrado = "No encontramos ese viaje.";
    public const string MensajeViajeCerrado = "Este viaje ya fue aprobado y no recibe más gastos.";
    public const string MensajeViajeConPlanilla = "La oficina lleva este viaje con la planilla en papel. Entrega tus recibos en la oficina.";
    public const string MensajeCerrarOficina = "Este viaje lo abrió la oficina. Avísale a la oficina cuando llegues.";

    /// <summary>
    /// Lo que acepta la app: fotos JPEG, PNG y WebP. El HEIC del iPhone se rechaza con un mensaje claro: convertirlo
    /// exige libheif (LGPL-3.0), que no tiene licencia permitida, y la foto se guarda tal cual por el EXIF.
    /// La app pide las fotos sin HEIC, así el iPhone las entrega en JPEG.
    /// </summary>
    public static readonly IReadOnlySet<string> TiposPermitidos = new HashSet<string>(StringComparer.Ordinal)
    {
        DetectorTipoArchivo.Jpeg.ContentType, DetectorTipoArchivo.Png.ContentType, DetectorTipoArchivo.Webp.ContentType,
    };

    public const string MensajeHeic =
        "Esa foto está en formato HEIC y no la podemos recibir. Tómala desde la app con el botón de la cámara, " +
        "o en el iPhone ve a Ajustes > Cámara > Formatos y elige \"Más compatible\".";

    public const int MaximoFotos = 4;

    public static readonly ReglasArchivos Reglas = new(
        "fotos", MaximoFotos, TiposPermitidos,
        "Toma la foto del recibo.",
        $"Puedes mandar hasta {MaximoFotos} fotos por gasto (por ejemplo, el frente y el respaldo).",
        "Una de las fotos llegó vacía. Tómala de nuevo.",
        "Solo se reciben fotos (JPG, PNG o WebP).",
        mb => $"La foto es muy pesada. Cada una puede pesar hasta {mb} MB.",
        "La foto tiene demasiada resolución. Tómala de nuevo con la cámara normal.",
        new Dictionary<string, string> { [DetectorTipoArchivo.Heic.ContentType] = MensajeHeic });

    private readonly AppDbContext _db;
    private readonly IAlmacenArchivos _almacen;
    private readonly IAuditoriaService _auditoria;
    private readonly TimeProvider _reloj;
    private readonly IReevaluadorAlertas _alertas;
    private readonly RecepcionArchivosSoporte _recepcion;
    private readonly ICuentaConductorService _cuenta;
    private readonly LiquidacionesOptions _reglas;

    public ConductorAppController(AppDbContext db, IAlmacenArchivos almacen, IAuditoriaService auditoria, TimeProvider reloj,
        IReevaluadorAlertas alertas, RecepcionArchivosSoporte recepcion, ICuentaConductorService cuenta, IOptions<LiquidacionesOptions> reglas)
    {
        _db = db;
        _almacen = almacen;
        _auditoria = auditoria;
        _reloj = reloj;
        _alertas = alertas;
        _recepcion = recepcion;
        _cuenta = cuenta;
        _reglas = reglas.Value;
    }

    // ------------------------------------------------------------------ Perfil y catálogos

    [HttpGet("perfil")]
    [ProducesResponseType(typeof(PerfilConductorDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Perfil(CancellationToken cancellationToken)
    {
        var c = await _db.Conductores.AsNoTracking().FirstAsync(x => x.Id == ConductorId, cancellationToken);
        var saldo = await _cuenta.ObtenerSaldoAsync(c.Id, cancellationToken);
        var aceptado = c.VersionConsentimiento == ConsentimientoConductor.Version;
        return Ok(new PerfilConductorDto(c.NombreCompleto, c.Codigo, saldo, TextosConductor.SaldoTexto(saldo), aceptado,
            c.VersionConsentimiento, c.ConsentimientoAceptadoEn));
    }

    /// <summary>Placas activas para abrir un viaje: solo la placa y el tipo.</summary>
    [HttpGet("vehiculos")]
    [ProducesResponseType(typeof(IReadOnlyList<VehiculoConductorDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Vehiculos(CancellationToken cancellationToken) =>
        Ok(await _db.Vehiculos.AsNoTracking().Where(v => v.Activo).OrderBy(v => v.Placa)
            .Select(v => new VehiculoConductorDto(v.Placa, v.Tipo)).ToListAsync(cancellationToken));

    // ------------------------------------------------------------------ Viajes

    [HttpGet("viajes")]
    [ProducesResponseType(typeof(PagedResultDto<ViajeConductorResumenDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Viajes([FromQuery] int pagina = 1, [FromQuery] int tamano = 20, CancellationToken cancellationToken = default)
    {
        pagina = Math.Clamp(pagina, 1, Validators.ReglasComunes.PaginaMaxima);
        tamano = Math.Clamp(tamano, 1, 50);
        var consulta = _db.Viajes.AsNoTracking().Where(v => v.ConductorId == ConductorId);
        var total = await consulta.CountAsync(cancellationToken);
        var items = await consulta.OrderByDescending(v => v.FechaInicio).ThenByDescending(v => v.Id)
            .Skip((pagina - 1) * tamano).Take(tamano)
            .Select(v => new ViajeConductorResumenDto(v.Id, v.Vehiculo!.Placa, v.Origen, v.Destino, v.Cliente, v.FechaInicio, v.FechaFin,
                v.Estado.ToString(), v.Flete, v.AnticipoDeclarado,
                _db.Soportes.Count(s => s.ViajeId == v.Id && s.BorradoEn == null),
                _db.Soportes.Where(s => s.ViajeId == v.Id && s.BorradoEn == null).Sum(s => (decimal?)s.ValorConductor) ?? 0m,
                _db.Soportes.Where(s => s.ViajeId == v.Id && s.Estado == EstadoSoporte.Aceptado).Sum(s => s.ValorAceptado) ?? 0m,
                v.CanalCreacion == CanalCreacionViaje.Panel))
            .ToListAsync(cancellationToken);
        return Ok(new PagedResultDto<ViajeConductorResumenDto>(items, total, pagina, tamano, (int)Math.Ceiling(total / (double)tamano)));
    }

    [HttpGet("viajes/{id:int}")]
    [ProducesResponseType(typeof(ViajeConductorDetalleDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Viaje(int id, CancellationToken cancellationToken)
    {
        var viaje = await _db.Viajes.AsNoTracking().Include(v => v.Vehiculo).Include(v => v.Traslados)
            .FirstOrDefaultAsync(v => v.Id == id && v.ConductorId == ConductorId, cancellationToken);
        if (viaje is null) return NoEncontrado();
        return Ok(await ADetalleAsync(viaje, cancellationToken));
    }

    /// <summary>
    /// Abre un viaje con las mismas reglas del panel y de la app de SharePoint: un viaje abierto o en revisión por
    /// conductor y por placa (409 con un mensaje claro). Se liquida con los soportes, como los de la app.
    /// </summary>
    [HttpPost("viajes")]
    [Idempotente]
    [EnableRateLimiting(LimitesPeticiones.PoliticaViajesConductor)]
    [ProducesResponseType(typeof(ViajeConductorDetalleDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> AbrirViaje([FromBody] AbrirViajeConductorDto dto, CancellationToken cancellationToken)
    {
        var placa = Placa.Normalizar(dto.Placa!);
        var vehiculo = await _db.Vehiculos.AsNoTracking().FirstOrDefaultAsync(v => v.Placa == placa && v.Activo, cancellationToken);
        if (vehiculo is null)
        {
            return Problemas.Validacion(HttpContext, new Dictionary<string, string[]> { ["placa"] = ["Esa placa no existe o no está activa."] });
        }
        if (await ViajeAbiertoAsync(v => v.ConductorId == ConductorId, cancellationToken) is { } propio)
        {
            return Conflicto("Ya tienes un viaje abierto", propio.CanalCreacion == CanalCreacionViaje.Panel
                ? $"La oficina ya tiene abierto tu viaje {propio.Placa} {propio.Origen} → {propio.Destino}. Envía tus gastos a ese viaje o pide que lo cierren."
                : $"Ya tienes abierto el viaje {propio.Placa} {propio.Origen} → {propio.Destino}. Termínalo antes de abrir otro.");
        }
        if (await ViajeAbiertoAsync(v => v.VehiculoId == vehiculo.Id, cancellationToken) is not null)
        {
            return Conflicto("Placa ocupada", $"La placa {vehiculo.Placa} ya tiene un viaje abierto o en revisión. Llama a la oficina.");
        }

        var ahora = _reloj.GetUtcNow().UtcDateTime;
        var viaje = new Viaje
        {
            ConductorId = ConductorId,
            VehiculoId = vehiculo.Id,
            Origen = dto.Origen!.Trim(),
            Destino = dto.Destino!.Trim(),
            Cliente = dto.Cliente!.Trim(),
            Manifiesto = string.IsNullOrWhiteSpace(dto.Manifiesto) ? null : dto.Manifiesto.Trim(),
            Flete = CalculadoraLiquidacion.Redondear(dto.Flete!.Value),
            AnticipoDeclarado = dto.Anticipo is { } a ? CalculadoraLiquidacion.Redondear(a) : null,
            FechaInicio = HoyColombia(),
            Estado = EstadoViaje.Abierto,
            SpItemId = null,
            ModoLiquidacion = ModoLiquidacion.Soportes,
            CanalCreacion = CanalCreacionViaje.AppConductor,
        };
        _db.Viajes.Add(viaje);
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ViajesController.EsViajeAbiertoDuplicado(ex, out var campo))
        {
            // Otro envío (o la oficina) abrió uno en este instante.
            return Conflicto("Ya hay un viaje abierto", campo == "conductor"
                ? "Ya tienes un viaje abierto o en revisión. Termínalo antes de abrir otro."
                : $"La placa {vehiculo.Placa} ya tiene un viaje abierto o en revisión. Llama a la oficina.");
        }
        Outbox.Encolar(_db, ConductorId, "ViajeAbiertoDesdeApp", ahora);
        _auditoria.Registrar(AccionesAuditoria.ViajeAbiertoDesdeApp, true, IdUsuario(), "Viaje", viaje.Id.ToString(CultureInfo.InvariantCulture),
            new { viaje.ConductorId, viaje.VehiculoId, canal = "AppWeb", viaje.Flete, anticipoDeclarado = viaje.AnticipoDeclarado });
        await _db.SaveChangesAsync(cancellationToken);

        var guardado = await _db.Viajes.AsNoTracking().Include(v => v.Vehiculo).Include(v => v.Traslados).FirstAsync(v => v.Id == viaje.Id, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, await ADetalleAsync(guardado, cancellationToken));
    }

    /// <summary>
    /// Un gasto con su foto (o hasta 4: frente y respaldo). Exige <c>Idempotency-Key</c>: la app lo genera al crear el
    /// gasto y lo reutiliza en cada reintento, aunque el gasto haya esperado horas en la cola sin señal.
    /// </summary>
    [HttpPost("viajes/{id:int}/soportes")]
    [Idempotente]
    [EnableRateLimiting(LimitesPeticiones.PoliticaSoportesConductor)]
    [RequestSizeLimit(Services.CargaOficina.CargaSoportes.TamanoMaximoEnvio)]
    [RequestFormLimits(MultipartBodyLengthLimit = Services.CargaOficina.CargaSoportes.TamanoMaximoEnvio)]
    [ProducesResponseType(typeof(SoporteConductorDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status415UnsupportedMediaType)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> AgregarSoporte(int id, [FromForm] SoporteConductorForm datos, [FromForm] List<IFormFile>? fotos,
        CancellationToken cancellationToken)
    {
        // Primero la propiedad, sin tomar nada: el viaje de otro responde 404 antes de leer las fotos.
        if (!await _db.Viajes.AnyAsync(v => v.Id == id && v.ConductorId == ConductorId, cancellationToken)) return NoEncontrado();

        var (leidos, error) = await _recepcion.LeerAsync(fotos ?? [], Reglas, cancellationToken);
        if (error is not null) return Respuesta(error);
        var phash = await _recepcion.HashesPerceptualesAsync(leidos, cancellationToken);

        IActionResult? problema = null;
        Soporte? soporte = null;
        await _alertas.EnTransaccionAsync(id, async () =>
        {
            var viaje = await _db.Viajes.Include(v => v.Conductor).FirstAsync(v => v.Id == id, cancellationToken);
            if (viaje.Estado is not (EstadoViaje.Abierto or EstadoViaje.EnRevision))
            {
                problema = Conflicto("Viaje aprobado", MensajeViajeCerrado);
                return false;
            }
            if (viaje.ModoLiquidacion != ModoLiquidacion.Soportes)
            {
                problema = Conflicto("Viaje con planilla", MensajeViajeConPlanilla);
                return false;
            }

            var guardados = new List<(ArchivoRecibido Leido, ArchivoAlmacenado Archivo)>();
            foreach (var leido in leidos)
            {
                await using var contenido = new MemoryStream(leido.Bytes, writable: false);
                // Tal cual llegó: sin recomprimir ni quitar el EXIF, que usan las alertas.
                guardados.Add((leido, await _almacen.GuardarAsync(viaje.Conductor!.Codigo, viaje.Id, contenido, cancellationToken)));
            }

            var ahora = _reloj.GetUtcNow().UtcDateTime;
            soporte = new Soporte
            {
                ViajeId = viaje.Id,
                SpItemId = null,
                Origen = OrigenSoporte.AppConductor,
                Tipo = Enum.Parse<TipoSoporte>(datos.Tipo!),
                ValorConductor = CalculadoraLiquidacion.Redondear(datos.Valor!.Value),
                CategoriaConductor = Texto(datos.Categoria, 60),
                Nota = Texto(datos.Nota, 500),
                NombreVendedor = Texto(datos.NombreVendedor, 150),
                DocumentoVendedor = Texto(datos.DocumentoVendedor, 30),
                CelularVendedor = Texto(datos.CelularVendedor, 20),
                CapturadoEn = null, // la hora de captura sale del EXIF de la foto, no del celular
                RecibidoEn = ahora,
                Estado = EstadoSoporte.Recibido,
            };
            soporte.SnapshotOriginal = Snapshot(soporte, guardados.Select(g => (g.Leido.Nombre, g.Archivo.Sha256)));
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

            Outbox.Encolar(_db, viaje.ConductorId, "SoporteRecibido", ahora);
            _auditoria.Registrar(AccionesAuditoria.SoporteRecibido, true, IdUsuario(), "Soporte", soporte.Id.ToString(CultureInfo.InvariantCulture),
                new
                {
                    soporte.ViajeId, canal = "AppWeb", tipo = soporte.Tipo.ToString(), soporte.ValorConductor,
                    archivos = guardados.Select(g => new { g.Archivo.Sha256, g.Archivo.ContentType, g.Archivo.TamanoBytes }),
                });
            await _db.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
        if (problema is not null) return problema;

        return StatusCode(StatusCodes.Status201Created, ASoporte(soporte!));
    }

    /// <summary>Termina el viaje: pasa a revisión de la oficina. Solo los que abrió el conductor.</summary>
    [HttpPost("viajes/{id:int}/cerrar")]
    [Idempotente]
    [ProducesResponseType(typeof(ViajeConductorDetalleDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Cerrar(int id, [FromBody] CerrarViajeConductorDto dto, CancellationToken cancellationToken)
    {
        if (!await _db.Viajes.AnyAsync(v => v.Id == id && v.ConductorId == ConductorId, cancellationToken)) return NoEncontrado();

        IActionResult? problema = null;
        await _alertas.EnTransaccionAsync(id, async () =>
        {
            var viaje = await _db.Viajes.FirstAsync(v => v.Id == id, cancellationToken);
            if (viaje.CanalCreacion != CanalCreacionViaje.AppConductor)
            {
                problema = Conflicto("Viaje de la oficina", MensajeCerrarOficina);
                return false;
            }
            if (viaje.Estado != EstadoViaje.Abierto)
            {
                problema = Conflicto("El viaje ya está terminado", viaje.Estado == EstadoViaje.EnRevision
                    ? "Este viaje ya está en revisión de la oficina." : "Este viaje ya fue aprobado.");
                return false;
            }
            var ahora = _reloj.GetUtcNow().UtcDateTime;
            var fin = dto.FechaFin ?? HoyColombia();
            viaje.FechaFin = fin < viaje.FechaInicio ? viaje.FechaInicio : fin;
            viaje.Estado = EstadoViaje.EnRevision;
            viaje.ActualizadoEn = ahora;
            Outbox.Encolar(_db, viaje.ConductorId, "ViajeEnviadoARevision", ahora);
            _auditoria.Registrar(AccionesAuditoria.ViajeEnviadoARevisionDesdeAppWeb, true, IdUsuario(), "Viaje",
                viaje.Id.ToString(CultureInfo.InvariantCulture), new { viaje.FechaFin });
            await _db.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
        if (problema is not null) return problema;

        var guardado = await _db.Viajes.AsNoTracking().Include(v => v.Vehiculo).Include(v => v.Traslados).FirstAsync(v => v.Id == id, cancellationToken);
        return Ok(await ADetalleAsync(guardado, cancellationToken));
    }

    /// <summary>El PDF de liquidación (el expediente de la aprobación más reciente). Solo de un viaje suyo.</summary>
    [HttpGet("viajes/{id:int}/liquidacion.pdf")]
    [EnableRateLimiting(LimitesPeticiones.PoliticaExportacion)]
    [Produces("application/pdf")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Liquidacion(int id, CancellationToken cancellationToken)
    {
        var expediente = await _db.ExpedientesViaje.AsNoTracking()
            .Where(e => e.ViajeId == id && e.Viaje!.ConductorId == ConductorId)
            .OrderByDescending(e => e.Numero).FirstOrDefaultAsync(cancellationToken);
        if (expediente is null)
        {
            return await _db.Viajes.AnyAsync(v => v.Id == id && v.ConductorId == ConductorId, cancellationToken)
                ? Problemas.Crear(HttpContext, StatusCodes.Status404NotFound, "Sin liquidación", "Este viaje todavía no tiene liquidación: la oficina no lo ha aprobado.")
                : NoEncontrado();
        }
        Stream contenido;
        try
        {
            contenido = _almacen.Abrir(expediente.RutaPdf);
        }
        catch (IOException)
        {
            return Problemas.Crear(HttpContext, StatusCodes.Status404NotFound, "Sin liquidación", "No encontramos el PDF. Pídelo en la oficina.");
        }
        Response.Headers[HeaderNames.XContentTypeOptions] = "nosniff";
        Response.Headers[HeaderNames.CacheControl] = "private, no-store";
        Response.Headers[HeaderNames.ContentDisposition] = new ContentDispositionHeaderValue("attachment")
            { FileNameStar = $"liquidacion-viaje-{id}.pdf" }.ToString();
        return File(contenido, "application/pdf");
    }

    // ------------------------------------------------------------------ Novedades

    [HttpGet("reportes")]
    [ProducesResponseType(typeof(IReadOnlyList<ReporteConductorAppDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Reportes(CancellationToken cancellationToken) =>
        Ok(await _db.ReportesConductor.AsNoTracking().Where(r => r.ConductorId == ConductorId)
            .OrderByDescending(r => r.Id).Take(50)
            .Select(r => new ReporteConductorAppDto(r.Id, r.Tipo.ToString(), r.ViajeId, r.Valor, r.Fecha, r.Nota, r.Estado.ToString(), r.Respuesta, r.CreadoEn))
            .ToListAsync(cancellationToken));

    [HttpPost("reportes")]
    [Idempotente]
    [EnableRateLimiting(LimitesPeticiones.PoliticaReportesConductor)]
    [ProducesResponseType(typeof(ReporteConductorAppDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Reportar([FromBody] CrearReporteConductorDto dto, CancellationToken cancellationToken)
    {
        if (dto.ViajeId is { } viajeId && !await _db.Viajes.AnyAsync(v => v.Id == viajeId && v.ConductorId == ConductorId, cancellationToken))
            return NoEncontrado();

        var ahora = _reloj.GetUtcNow().UtcDateTime;
        var reporte = new ReporteConductor
        {
            ConductorId = ConductorId,
            ViajeId = dto.ViajeId,
            SpItemId = null,
            Tipo = Enum.Parse<TipoReporteConductor>(dto.Tipo!),
            Valor = dto.Valor is { } v ? CalculadoraLiquidacion.Redondear(v) : null,
            Fecha = dto.Fecha,
            Nota = Texto(dto.Nota, 500),
            Estado = EstadoReporteConductor.Pendiente,
            CreadoEn = ahora,
        };
        _db.ReportesConductor.Add(reporte);
        await _db.SaveChangesAsync(cancellationToken);
        _auditoria.Registrar(AccionesAuditoria.ReporteConductorRecibido, true, IdUsuario(), "ReporteConductor", reporte.Id.ToString(CultureInfo.InvariantCulture),
            new { canal = "AppWeb", tipo = reporte.Tipo.ToString(), reporte.ViajeId, reporte.Valor });
        await _db.SaveChangesAsync(cancellationToken);
        return StatusCode(StatusCodes.Status201Created, new ReporteConductorAppDto(reporte.Id, reporte.Tipo.ToString(), reporte.ViajeId,
            reporte.Valor, reporte.Fecha, reporte.Nota, reporte.Estado.ToString(), reporte.Respuesta, reporte.CreadoEn));
    }

    // ------------------------------------------------------------------ Auxiliares

    private int ConductorId => SesionConductor.ConductorDe(User)
        ?? throw new InvalidOperationException("La política SoloConductor garantiza el conductor de la sesión.");

    private Guid? IdUsuario() => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    /// <summary>Colombia no tiene horario de verano: UTC−5 todo el año.</summary>
    private DateOnly HoyColombia() => DateOnly.FromDateTime(_reloj.GetUtcNow().UtcDateTime.AddHours(-5));

    private sealed record Abierto(CanalCreacionViaje CanalCreacion, string Placa, string Origen, string Destino);

    private Task<Abierto?> ViajeAbiertoAsync(System.Linq.Expressions.Expression<Func<Viaje, bool>> filtro, CancellationToken ct) =>
        _db.Viajes.AsNoTracking().Where(filtro).Where(v => v.Estado == EstadoViaje.Abierto || v.Estado == EstadoViaje.EnRevision)
            .Select(v => new Abierto(v.CanalCreacion, v.Vehiculo!.Placa, v.Origen, v.Destino)).FirstOrDefaultAsync(ct);

    private async Task<ViajeConductorDetalleDto> ADetalleAsync(Viaje v, CancellationToken ct)
    {
        var soportes = await _db.Soportes.AsNoTracking().Where(s => s.ViajeId == v.Id && s.BorradoEn == null)
            .OrderByDescending(s => s.RecibidoEn).ThenByDescending(s => s.Id).ToListAsync(ct);
        var tieneLiquidacion = await _db.ExpedientesViaje.AnyAsync(e => e.ViajeId == v.Id, ct);
        return new ViajeConductorDetalleDto(v.Id, v.Vehiculo!.Placa, v.Origen, v.Destino, v.Cliente, v.Manifiesto, v.FechaInicio, v.FechaFin,
            v.Estado.ToString(), v.Flete, v.AnticipoDeclarado, v.CanalCreacion == CanalCreacionViaje.Panel, Mensaje(v),
            v.Traslados.OrderBy(t => t.Fecha).ThenBy(t => t.Id).Select(TextosConductor.LineaTraslado).ToList(),
            soportes.Select(ASoporte).ToList(),
            PuedeAgregarSoportes: v.Estado is EstadoViaje.Abierto or EstadoViaje.EnRevision && v.ModoLiquidacion == ModoLiquidacion.Soportes,
            PuedeCerrar: v.Estado == EstadoViaje.Abierto && v.CanalCreacion == CanalCreacionViaje.AppConductor,
            TieneLiquidacion: tieneLiquidacion);
    }

    /// <summary>El mensaje del viaje en la app web (en la de SharePoint, el cierre pedía la foto de la planilla).</summary>
    private static string Mensaje(Viaje v) => v.Estado switch
    {
        EstadoViaje.Abierto when v.CanalCreacion == CanalCreacionViaje.Panel && v.ModoLiquidacion == ModoLiquidacion.Planilla =>
            "La oficina abrió este viaje y lo lleva con la planilla en papel.",
        EstadoViaje.Abierto when v.CanalCreacion == CanalCreacionViaje.Panel => "La oficina abrió este viaje. Agrega aquí tus gastos.",
        EstadoViaje.Abierto => "Viaje abierto. Agrega tus gastos y, al llegar, toca «Terminar viaje».",
        _ => TextosConductor.MensajeViaje(v),
    };

    private static SoporteConductorDto ASoporte(Soporte s) => new(s.Id, s.Tipo.ToString(), s.CategoriaConductor, s.ValorConductor,
        s.Estado == EstadoSoporte.Aceptado ? s.ValorAceptado : null,
        s.Estado switch
        {
            EstadoSoporte.Recibido => "Recibido",
            EstadoSoporte.Aceptado => "Aprobado",
            EstadoSoporte.Rechazado => "Rechazado",
            _ => "EnRevision",
        },
        s.Estado == EstadoSoporte.Rechazado ? s.MotivoRechazo : s.EditadoTrasAprobacion ? TextosConductor.AvisoEdicionTrasAprobacion : null,
        TextosConductor.ProveedorLeido(s), s.RecibidoEn,
        s.Origen == OrigenSoporte.CargadoPorOficina ? "Oficina" : s.SpItemId is null ? "App" : "SharePoint");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    /// <summary>Lo que envió el conductor, tal cual (campos y SHA-256 de las fotos). Nunca se modifica.</summary>
    private static string Snapshot(Soporte s, IEnumerable<(string Nombre, string Sha256)> adjuntos) =>
        JsonSerializer.Serialize(new
        {
            origen = s.Origen.ToString(),
            canal = "AppWeb",
            campos = new SortedDictionary<string, object?>(StringComparer.Ordinal)
            {
                ["Categoria"] = s.CategoriaConductor,
                ["CelularVendedor"] = s.CelularVendedor,
                ["DocumentoVendedor"] = s.DocumentoVendedor,
                ["NombreVendedor"] = s.NombreVendedor,
                ["Nota"] = s.Nota,
                ["Tipo"] = s.Tipo.ToString(),
                ["ValorConductor"] = s.ValorConductor,
            },
            adjuntos = adjuntos.OrderBy(a => a.Nombre, StringComparer.Ordinal).ThenBy(a => a.Sha256, StringComparer.Ordinal)
                .Select(a => new { nombre = a.Nombre, sha256 = a.Sha256 }),
        }, Json);

    private static string? Texto(string? texto, int maximo) =>
        string.IsNullOrWhiteSpace(texto) ? null : SharePoint.MapeoSharePoint.QuitarControles(texto).Trim() is var t && t.Length > maximo ? t[..maximo] : SharePoint.MapeoSharePoint.QuitarControles(texto).Trim();

    private ObjectResult NoEncontrado() => Problemas.Crear(HttpContext, StatusCodes.Status404NotFound, "No encontrado", MensajeNoEncontrado);

    private ObjectResult Conflicto(string titulo, string detalle) => Problemas.Crear(HttpContext, StatusCodes.Status409Conflict, titulo, detalle);

    private IActionResult Respuesta(ProblemaArchivos p) => p.Campo is { } campo
        ? Problemas.Validacion(HttpContext, new Dictionary<string, string[]> { [campo] = [p.Detalle] })
        : Problemas.Crear(HttpContext, p.Status, p.Titulo, p.Detalle);
}
