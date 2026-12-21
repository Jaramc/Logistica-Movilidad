using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using LogisticaBackend.Auth;
using LogisticaBackend.Data;
using LogisticaBackend.Data.Configurations;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Domain.Services;
using LogisticaBackend.DTOs;
using LogisticaBackend.Middleware;
using LogisticaBackend.Services;
using LogisticaBackend.Services.Idempotencia;

namespace LogisticaBackend.Controllers;

[ApiController]
[Route("api/viajes")]
[Produces("application/json")]
public class ViajesController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ICuentaConductorService _cuenta;
    private readonly IAuditoriaService _auditoria;
    private readonly TimeProvider _reloj;
    private readonly IReevaluadorAlertas _alertas;
    private readonly Services.Expedientes.IExpedienteService _expedientes;
    private readonly ILogger<ViajesController> _log;

    public ViajesController(AppDbContext db, ICuentaConductorService cuenta, IAuditoriaService auditoria, TimeProvider reloj,
        IReevaluadorAlertas alertas, Services.Expedientes.IExpedienteService expedientes, ILogger<ViajesController> log)
    {
        _alertas = alertas;
        _expedientes = expedientes;
        _log = log;
        _db = db;
        _cuenta = cuenta;
        _auditoria = auditoria;
        _reloj = reloj;
    }

    [HttpGet]
    [Authorize(Policy = Politicas.PuedeLeer)]
    [ProducesResponseType(typeof(PagedResultDto<ViajeResumenDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Listar([FromQuery] ConsultaViajesDto consulta, CancellationToken cancellationToken)
    {
        var query = _db.Viajes.AsNoTracking().Include(v => v.Conductor).Include(v => v.Vehiculo).AsQueryable();

        if (!string.IsNullOrWhiteSpace(consulta.Estado) && Enum.TryParse<EstadoViaje>(consulta.Estado, out var estado))
        {
            query = query.Where(v => v.Estado == estado);
        }
        if (!string.IsNullOrWhiteSpace(consulta.Semaforo) && Enum.TryParse<Semaforo>(consulta.Semaforo, out var semaforo))
        {
            query = query.Where(v => v.Semaforo == semaforo);
        }
        if (consulta.ConductorId is { } conductorId) query = query.Where(v => v.ConductorId == conductorId);
        if (consulta.VehiculoId is { } vehiculoId) query = query.Where(v => v.VehiculoId == vehiculoId);
        if (!string.IsNullOrWhiteSpace(consulta.Placa))
        {
            var placa = Domain.Services.Placa.Normalizar(consulta.Placa);
            query = query.Where(v => v.Vehiculo!.Placa.StartsWith(placa));
        }
        if (consulta.Desde is { } desde) query = query.Where(v => v.FechaInicio >= desde);
        if (consulta.Hasta is { } hasta) query = query.Where(v => v.FechaInicio <= hasta);

        var totalCount = await query.CountAsync(cancellationToken);
        var totalPages = (int)Math.Ceiling(totalCount / (double)consulta.Tamano);

        var items = await query
            .OrderByDescending(v => v.FechaInicio).ThenByDescending(v => v.Id)
            .Skip((consulta.Pagina - 1) * consulta.Tamano)
            .Take(consulta.Tamano)
            .Select(v => new ViajeResumenDto(
                v.Id, v.ConductorId, v.Conductor!.Codigo, v.Conductor.NombreCompleto, v.VehiculoId, v.Vehiculo!.Placa,
                v.Origen, v.Destino, v.Cliente, v.Flete, v.FechaInicio, v.FechaFin,
                v.Estado.ToString(), v.SaldoViaje, v.AprobadoEn, v.Semaforo.ToString(),
                _db.AlertasViaje.Count(a => a.ViajeId == v.Id && a.Estado == EstadoAlerta.Abierta)))
            .ToListAsync(cancellationToken);

        return Ok(new PagedResultDto<ViajeResumenDto>(items, totalCount, consulta.Pagina, consulta.Tamano, totalPages));
    }

    [HttpGet("{id:int}")]
    [Authorize(Policy = Politicas.PuedeLeer)]
    [ProducesResponseType(typeof(ViajeDetalleDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ObtenerPorId(int id, CancellationToken cancellationToken)
    {
        var viaje = await CargarViajeAsync(id, cancellationToken);
        if (viaje is null) return NoEncontradoViaje();
        return Ok(await ADetalleAsync(viaje, cancellationToken));
    }

    /// <summary>Abre un viaje. Solo Revisor o Administrador.</summary>
    [HttpPost]
    [Authorize(Policy = Politicas.PuedeRevisar)]
    [ProducesResponseType(typeof(ViajeDetalleDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Abrir([FromBody] AbrirViajeDto dto, CancellationToken cancellationToken)
    {
        var conductor = await _db.Conductores.AsNoTracking().FirstOrDefaultAsync(c => c.Id == dto.ConductorId, cancellationToken);
        if (conductor is null || !conductor.Activo)
        {
            return Problemas.Validacion(HttpContext, new Dictionary<string, string[]> { ["conductorId"] = new[] { "El conductor no existe o está inactivo." } });
        }
        var vehiculo = await _db.Vehiculos.AsNoTracking().FirstOrDefaultAsync(v => v.Id == dto.VehiculoId, cancellationToken);
        if (vehiculo is null || !vehiculo.Activo)
        {
            return Problemas.Validacion(HttpContext, new Dictionary<string, string[]> { ["vehiculoId"] = new[] { "El vehículo no existe o está inactivo." } });
        }

        var viaje = new Viaje
        {
            ConductorId = dto.ConductorId,
            VehiculoId = dto.VehiculoId,
            Origen = dto.Origen.Trim(),
            Destino = dto.Destino.Trim(),
            Cliente = dto.Cliente.Trim(),
            Manifiesto = string.IsNullOrWhiteSpace(dto.Manifiesto) ? null : dto.Manifiesto.Trim(),
            Flete = dto.Flete,
            FechaInicio = dto.FechaInicio,
            Estado = EstadoViaje.Abierto,
            CreadoPorUsuarioId = IdActual(),
            CanalCreacion = CanalCreacionViaje.Panel,
            // Con soportes, la oficina carga los soportes que le manden y el saldo sale de ellos (con alertas y expediente).
            ModoLiquidacion = string.Equals(dto.ModoLiquidacion, nameof(ModoLiquidacion.Soportes), StringComparison.Ordinal)
                ? ModoLiquidacion.Soportes : ModoLiquidacion.Planilla,
        };
        _db.Viajes.Add(viaje);

        // Fase 3, bloque 7: el viaje y su auditoría en una sola transacción (la auditoría necesita el id).
        await using (var transaccion = await _db.Database.BeginTransactionAsync(cancellationToken))
        {
            try
            {
                await _db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (EsViajeAbiertoDuplicado(ex, out var campo))
            {
                return Problem(statusCode: StatusCodes.Status409Conflict, title: "Ya hay un viaje abierto",
                    detail: campo == "conductor"
                        ? "Este conductor ya tiene un viaje abierto o en revisión."
                        : "Este vehículo ya tiene un viaje abierto o en revisión.");
            }
            Traslado? anticipo = null;
            if (dto.Anticipo is { } valorAnticipo)
            {
                // El anticipo inicial es un traslado más: el saldo usa los traslados.
                anticipo = new Traslado
                {
                    ViajeId = viaje.Id,
                    Fecha = viaje.FechaInicio,
                    Valor = CalculadoraLiquidacionRedondear(valorAnticipo),
                    Medio = Enum.TryParse<MedioTraslado>(dto.MedioAnticipo, out var medio) ? medio : MedioTraslado.Transferencia,
                    Nota = NotaAnticipoInicial,
                    RegistradoPorUsuarioId = IdActual(),
                    CreadoEn = _reloj.GetUtcNow().UtcDateTime,
                };
                _db.Traslados.Add(anticipo);
                await _db.SaveChangesAsync(cancellationToken);
            }
            _auditoria.Registrar(AccionesAuditoria.ViajeAbierto, true, IdActual(), "Viaje", viaje.Id.ToString(),
                new { viaje.ConductorId, viaje.VehiculoId, modo = viaje.ModoLiquidacion.ToString(), canal = viaje.CanalCreacion.ToString(),
                      anticipo = anticipo?.Valor, trasladoId = anticipo?.Id });
            await _db.SaveChangesAsync(cancellationToken);
            await transaccion.CommitAsync(cancellationToken);
        }

        var detalle = await ADetalleAsync((await CargarViajeAsync(viaje.Id, cancellationToken))!, cancellationToken);
        return CreatedAtAction(nameof(ObtenerPorId), new { id = viaje.Id }, detalle);
    }

    [HttpPost("{id:int}/traslados")]
    [Idempotente]
    [Authorize(Policy = Politicas.PuedeRevisar)]
    [ProducesResponseType(typeof(TrasladoDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> RegistrarTraslado(int id, [FromBody] RegistrarTrasladoDto dto, CancellationToken cancellationToken)
    {
        Traslado? traslado = null;
        IActionResult? problema = null;
        // H36: el estado se revisa con el conductor y el viaje ya tomados (orden único). Si la
        // aprobación llegó antes, aquí se ve el viaje aprobado y se responde 409.
        await _alertas.EnTransaccionAsync(id, async () =>
        {
            var viaje = await _db.Viajes.FirstOrDefaultAsync(v => v.Id == id, cancellationToken);
            if (viaje is null)
            {
                problema = NoEncontradoViaje();
                return false;
            }
            if (viaje.Estado is not (EstadoViaje.Abierto or EstadoViaje.EnRevision))
            {
                problema = Problem(statusCode: StatusCodes.Status409Conflict, title: "Viaje ya aprobado",
                    detail: "El viaje ya fue aprobado; no se pueden registrar más traslados.");
                return false;
            }

            var ahora = _reloj.GetUtcNow().UtcDateTime;
            traslado = new Traslado
            {
                ViajeId = id,
                Fecha = dto.Fecha,
                Valor = CalculadoraLiquidacionRedondear(dto.Valor),
                Medio = Enum.Parse<MedioTraslado>(dto.Medio),
                Nota = string.IsNullOrWhiteSpace(dto.Nota) ? null : dto.Nota.Trim(),
                RegistradoPorUsuarioId = IdActual(),
                CreadoEn = ahora,
            };
            _db.Traslados.Add(traslado);
            viaje.ActualizadoEn = ahora;
            Outbox.Encolar(_db, viaje.ConductorId, "TrasladoRegistrado", ahora);
            // La operación, su auditoría y las alertas, en una sola transacción (la auditoría necesita el id).
            await _db.SaveChangesAsync(cancellationToken);
            _auditoria.Registrar(AccionesAuditoria.TrasladoRegistrado, true, IdActual(), "Traslado", traslado.Id.ToString(),
                new { viajeId = id, traslado.Valor });
            await _db.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
        if (problema is not null) return problema;

        return StatusCode(StatusCodes.Status201Created,
            new TrasladoDto(traslado!.Id, traslado.Fecha, traslado.Valor, traslado.Medio.ToString(), traslado.Nota, traslado.CreadoEn));
    }

    /// <summary>
    /// Exige planilla + al menos un traslado (422 si falta). Si el anticipo escrito en la planilla
    /// difiere de la suma de traslados, guarda igual pero devuelve una advertencia.
    /// </summary>
    [HttpPost("{id:int}/aprobar")]
    [Authorize(Policy = Politicas.PuedeRevisar)]
    [ProducesResponseType(typeof(AprobarViajeRespuestaDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Aprobar(int id, [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] AprobarViajeDto? dto,
        CancellationToken cancellationToken)
    {
        var resultado = await _cuenta.CerrarViajeAsync(id, IdActual(),
            new AprobacionViaje(User.IsInRole(Roles.Administrador), dto?.Justificacion), cancellationToken);

        // Fase 3, bloque 4: el expediente sale con la aprobación ya confirmada. Si falla, la aprobación
        // no se revierte: el viaje queda con el expediente pendiente y la tarea de reintentos lo genera.
        try
        {
            await _expedientes.GenerarAsync(id, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogError(ex, "No se pudo generar el expediente del viaje {ViajeId}; queda pendiente.", id);
            await _auditoria.RegistrarAparteAsync(AccionesAuditoria.ExpedienteFallido, false, IdActual(), "Viaje", id.ToString(),
                new { viajeId = id, tipo = ex.GetType().Name }, CancellationToken.None);
        }

        var advertencias = new List<string>();
        if (resultado.AnticipoDeclarado != resultado.AnticipoTraslados)
        {
            advertencias.Add("El anticipo escrito en la planilla no coincide con los traslados registrados.");
        }

        var viaje = await CargarViajeAsync(id, cancellationToken);
        var detalle = await ADetalleAsync(viaje!, cancellationToken);
        return Ok(new AprobarViajeRespuestaDto(detalle, advertencias.Count > 0 ? advertencias : null));
    }

    public const string NotaAnticipoInicial = "Anticipo inicial al abrir el viaje (oficina)";

    public const string MensajeNoSePuedeLiquidarConSoportes =
        "Solo se puede pasar a liquidar con soportes un viaje abierto o en revisión, con planilla y sin planilla revisada.";

    /// <summary>
    /// Pasa un viaje del panel de modo Planilla a modo Soportes, para que la oficina cargue sus soportes. Solo si
    /// está abierto o en revisión y la planilla no se ha revisado (el saldo todavía no salió de ella). Queda en la
    /// auditoría y las alertas del viaje se evalúan en la misma transacción.
    /// </summary>
    [HttpPost("{id:int}/liquidar-con-soportes")]
    [Authorize(Policy = Politicas.PuedeRevisar)]
    [ProducesResponseType(typeof(ViajeDetalleDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> LiquidarConSoportes(int id, [FromBody] LiquidarConSoportesDto dto, CancellationToken cancellationToken)
    {
        IActionResult? problema = null;
        await _alertas.EnTransaccionAsync(id, async () =>
        {
            var viaje = await _db.Viajes.Include(v => v.Planilla).FirstOrDefaultAsync(v => v.Id == id, cancellationToken);
            if (viaje is null)
            {
                problema = NoEncontradoViaje();
                return false;
            }
            if (!PuedeLiquidarConSoportes(viaje))
            {
                problema = Problem(statusCode: StatusCodes.Status409Conflict, title: "No se puede cambiar la forma de liquidar",
                    detail: MensajeNoSePuedeLiquidarConSoportes);
                return false;
            }
            viaje.ModoLiquidacion = ModoLiquidacion.Soportes;
            viaje.ActualizadoEn = _reloj.GetUtcNow().UtcDateTime;
            _auditoria.Registrar(AccionesAuditoria.ViajeLiquidaConSoportes, true, IdActual(), "Viaje", viaje.Id.ToString(),
                new { anterior = nameof(ModoLiquidacion.Planilla), nuevo = nameof(ModoLiquidacion.Soportes),
                      motivo = string.IsNullOrWhiteSpace(dto.Motivo) ? null : dto.Motivo.Trim() });
            await _db.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
        if (problema is not null) return problema;
        return Ok(await ADetalleAsync((await CargarViajeAsync(id, cancellationToken))!, cancellationToken));
    }

    private static bool PuedeLiquidarConSoportes(Viaje v) =>
        v.ModoLiquidacion == ModoLiquidacion.Planilla && v.Estado is EstadoViaje.Abierto or EstadoViaje.EnRevision
        && v.Planilla?.EstadoRevision is null or EstadoRevision.Pendiente;

    /// <summary>Solo Administrador, y solo si el viaje no tiene pagos. Revierte el CierreViaje y lo deja Abierto.</summary>
    [HttpPost("{id:int}/reabrir")]
    [Authorize(Policy = Politicas.SoloAdministrador)]
    [ProducesResponseType(typeof(ViajeDetalleDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Reabrir(int id, [FromBody] ReabrirViajeDto dto, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(dto.Motivo))
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Motivo requerido",
                detail: "Debe indicar el motivo de la reapertura.");
        }

        await _cuenta.ReabrirViajeAsync(id, dto.Motivo.Trim(), IdActual(), cancellationToken);

        var viaje = await CargarViajeAsync(id, cancellationToken);
        return Ok(await ADetalleAsync(viaje!, cancellationToken));
    }

    // ---------------------------------------------------------------- auxiliares

    private Task<Viaje?> CargarViajeAsync(int id, CancellationToken cancellationToken) =>
        _db.Viajes.AsNoTracking()
            .Include(v => v.Conductor).Include(v => v.Vehiculo).Include(v => v.Traslados).Include(v => v.Planilla)
            .FirstOrDefaultAsync(v => v.Id == id, cancellationToken);

    private async Task<ViajeDetalleDto> ADetalleAsync(Viaje v, CancellationToken cancellationToken)
    {
        var anticipoTraslados = v.Traslados.Sum(t => t.Valor);
        var pendiente = await _cuenta.ObtenerPendienteViajeAsync(v.Id, cancellationToken);
        return new ViajeDetalleDto(
            v.Id, v.ConductorId, v.Conductor!.Codigo, v.Conductor.NombreCompleto, v.VehiculoId, v.Vehiculo!.Placa,
            v.Origen, v.Destino, v.Cliente, v.Manifiesto, v.Flete, v.FechaInicio, v.FechaFin, v.Estado.ToString(),
            v.SaldoViaje, pendiente, anticipoTraslados, v.Planilla?.Id,
            v.Traslados.OrderBy(t => t.Fecha).Select(t => new TrasladoDto(t.Id, t.Fecha, t.Valor, t.Medio.ToString(), t.Nota, t.CreadoEn)).ToList(),
            v.AnticipoDeclarado, v.SpItemId is not null, v.Planilla?.EstadoRevision == EstadoRevision.Pendiente,
            v.ModoLiquidacion.ToString(), v.Semaforo.ToString(),
            await _db.AlertasViaje.CountAsync(a => a.ViajeId == v.Id && a.Estado == EstadoAlerta.Abierta, cancellationToken),
            v.JustificacionAprobacion, v.ExpedientePendiente,
            await _db.ExpedientesViaje.CountAsync(e => e.ViajeId == v.Id, cancellationToken),
            AvisosPlanilla(v), v.CanalCreacion.ToString(), PuedeLiquidarConSoportes(v));
    }

    // H04: lo que hay que corregir en las fechas de la planilla antes de aprobar. Un borrador de la app se
    // guarda aunque sus fechas no quepan (para no perder la foto); el aviso lo muestra en "Revisar planilla".
    private List<string>? AvisosPlanilla(Viaje v)
    {
        if (v.Planilla is not { } p || v.Estado is EstadoViaje.Aprobado or EstadoViaje.Saldado) return null;
        var avisos = FechasPlanilla.Validar(p.FechaInicial, p.FechaFinal, v.FechaInicio, FechaNegocio.Hoy(_reloj), "aprobar")
            .Select(e => e.Mensaje).ToList();
        // Antes de aprobar, la fecha de fin del viaje es la que puso el conductor en la app.
        if (v.SpItemId is not null && FechasPlanilla.AdvertenciaFechaApp(v.FechaFin, p.FechaFinal) is { } aviso) avisos.Add(aviso);
        return avisos.Count > 0 ? avisos : null;
    }

    private Guid? IdActual()
    {
        var valor = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(valor, out var id) ? id : null;
    }

    private static decimal CalculadoraLiquidacionRedondear(decimal valor) => Domain.Services.CalculadoraLiquidacion.Redondear(valor);

    internal static bool EsViajeAbiertoDuplicado(DbUpdateException ex, out string campo)
    {
        campo = string.Empty;
        if (ex.InnerException is not Npgsql.PostgresException pg || pg.SqlState != Npgsql.PostgresErrorCodes.UniqueViolation) return false;
        if (pg.ConstraintName == RestriccionesCatalogos.ConductorAbiertoUnico) { campo = "conductor"; return true; }
        if (pg.ConstraintName == RestriccionesCatalogos.VehiculoAbiertoUnico) { campo = "vehiculo"; return true; }
        return false;
    }

    private ObjectResult NoEncontradoViaje() =>
        Problem(statusCode: StatusCodes.Status404NotFound, title: "No encontrado", detail: "El viaje no existe.");
}
