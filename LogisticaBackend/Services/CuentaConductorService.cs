using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Domain.Services;

namespace LogisticaBackend.Services;

/// <summary>Resultado de cerrar un viaje: lo que el controlador necesita para construir la respuesta y sus advertencias.</summary>
public sealed record CierreViajeResultado(
    decimal SaldoViaje,
    EstadoViaje Estado,
    decimal AnticipoTraslados,
    decimal AnticipoDeclarado);

/// <summary>Quién aprueba y, si el viaje (modo Soportes) está en rojo, por qué.</summary>
public sealed record AprobacionViaje(bool EsAdministrador, string? Justificacion);

public interface ICuentaConductorService
{
    /// <summary>Solo si el conductor no tiene ningún movimiento; si ya tiene, lanza un 409.</summary>
    Task<MovimientoSaldo> RegistrarSaldoInicialAsync(
        int conductorId, decimal valor, DateOnly fechaCorte, string justificacion, Guid? usuarioId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Calcula el saldo del viaje y crea el movimiento CierreViaje. Modo Planilla: TotalGastos de la
    /// planilla − Σ traslados. Modo Soportes: el saldo calculado de la conciliación.
    /// </summary>
    /// <remarks>
    /// Modo Soportes (fase 3): reevalúa las alertas en la misma transacción; 422 con la lista si hay
    /// alertas abiertas; si el semáforo queda en rojo, solo un Administrador (403) y con justificación (422).
    /// </remarks>
    Task<CierreViajeResultado> CerrarViajeAsync(int viajeId, Guid? usuarioId, AprobacionViaje? aprobacion = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Revierte el CierreViaje de un viaje aprobado (crea un Ajuste exactamente contrario, ligado al
    /// viaje) y lo deja Abierto. Solo si el viaje no tiene pagos ligados ni el conductor tiene pagos
    /// (PagoEmpresa o DescuentoNomina) registrados después del CierreViaje que se revierte.
    /// </summary>
    Task<MovimientoSaldo> ReabrirViajeAsync(int viajeId, string motivo, Guid? usuarioId, CancellationToken cancellationToken = default);

    /// <summary>Crea el PagoSaldo y su movimiento. PagoEmpresa resta, DescuentoNomina suma (ambos valores siempre positivos).</summary>
    Task<MovimientoSaldo> RegistrarPagoAsync(
        int conductorId, int? viajeId, TipoPago tipo, decimal valor, DateOnly fecha,
        string? quincena, string? medio, string? nota, Guid? usuarioId, CancellationToken cancellationToken = default);

    /// <summary>Corrección manual con signo libre. La justificación es obligatoria.</summary>
    Task<MovimientoSaldo> RegistrarAjusteAsync(
        int conductorId, decimal valor, string justificacion, Guid? usuarioId, CancellationToken cancellationToken = default);

    Task<decimal> ObtenerSaldoAsync(int conductorId, CancellationToken cancellationToken = default);

    /// <summary>Saldo de todos los conductores con movimientos, en una sola consulta. El que no aparece no tiene ninguno.</summary>
    Task<IReadOnlyDictionary<int, decimal>> ObtenerSaldosAsync(CancellationToken cancellationToken = default);

    Task<(IReadOnlyList<MovimientoSaldo> Items, int TotalCount)> ObtenerMovimientosAsync(
        int conductorId, int pagina, int tamano, CancellationToken cancellationToken = default);

    /// <summary>Partidas con pendiente distinto de cero (Inicial, CierreViaje y Ajuste sin viaje), de la más antigua a la más nueva.</summary>
    Task<IReadOnlyList<PartidaCuenta>> ObtenerPartidasPendientesAsync(int conductorId, CancellationToken cancellationToken = default);

    /// <summary>Pendiente de la partida CierreViaje de un viaje concreto. Null si el viaje nunca se aprobó (sin CierreViaje).</summary>
    Task<decimal?> ObtenerPendienteViajeAsync(int viajeId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Único punto que escribe en movimientos_saldo. Cada escritura bloquea la fila del conductor
/// (SELECT ... FOR UPDATE) dentro de una transacción, para que dos movimientos simultáneos del
/// mismo conductor nunca partan del mismo saldo. Convención de signo: positivo = la empresa le
/// debe al conductor. Después de cada movimiento se recalcula la compensación (CompensacionCuenta)
/// y se sincroniza el estado (Aprobado/Saldado) de los viajes del conductor.
/// </summary>
public sealed class CuentaConductorService : ICuentaConductorService
{
    public const string MensajePlanillaSinRevisar =
        "La planilla del viaje no ha sido revisada. Ábrela, corrige lo que haga falta y guárdala antes de aprobar.";

    private readonly AppDbContext _db;
    private readonly TimeProvider _reloj;
    private readonly IAuditoriaService _auditoria;
    private readonly IConciliacionService _conciliacion;
    private readonly IReevaluadorAlertas _alertas;
    private readonly BloqueoViaje _bloqueo;

    public CuentaConductorService(AppDbContext db, TimeProvider reloj, IAuditoriaService auditoria, IConciliacionService conciliacion,
        IReevaluadorAlertas alertas, BloqueoViaje bloqueo)
    {
        _alertas = alertas;
        _bloqueo = bloqueo;
        _db = db;
        _reloj = reloj;
        _auditoria = auditoria;
        _conciliacion = conciliacion;
    }

    public async Task<MovimientoSaldo> RegistrarSaldoInicialAsync(
        int conductorId, decimal valor, DateOnly fechaCorte, string justificacion, Guid? usuarioId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(justificacion))
        {
            throw new ReglaDeNegocioException(StatusCodes.Status422UnprocessableEntity, "El saldo inicial exige una justificación.");
        }

        var movimiento = await EjecutarAsync(conductorId, [], async (saldoAnterior, ct) =>
        {
            if (saldoAnterior.TieneMovimientos)
            {
                throw new ReglaDeNegocioException(StatusCodes.Status409Conflict,
                    "El conductor ya tiene movimientos registrados; no se puede asignar un saldo inicial de nuevo.");
            }
            return NuevoMovimiento(conductorId, TipoMovimientoSaldo.Inicial, valor, saldoAnterior.Valor, fechaCorte, justificacion, null, null, usuarioId);
        }, cancellationToken,
            auditar: m => _auditoria.Registrar(AccionesAuditoria.SaldoInicialRegistrado, true, usuarioId, "Conductor", conductorId.ToString(),
                new { conductorId, valor = m.Valor, saldoResultante = m.SaldoResultante }));
        return movimiento;
    }

    public async Task<CierreViajeResultado> CerrarViajeAsync(int viajeId, Guid? usuarioId, AprobacionViaje? aprobacion = null, CancellationToken cancellationToken = default)
    {
        var conductorId = await ConductorDelViajeAsync(viajeId, cancellationToken);
        var ahora = _reloj.GetUtcNow().UtcDateTime;
        Viaje viaje = null!;
        decimal saldoViaje = 0m, anticipoTraslados = 0m;
        DateOnly? fechaFinApp = null;

        // H36: el estado, la planilla y el saldo (la conciliación) se leen con el conductor y el viaje
        // ya tomados. Aceptar un soporte, justificar o registrar un traslado esperan, o llegan después y
        // encuentran el viaje aprobado.
        await EjecutarAsync(conductorId, [viajeId], async (saldoAnterior, ct) =>
        {
            viaje = await _db.Viajes.Include(v => v.Planilla).Include(v => v.Traslados).FirstAsync(v => v.Id == viajeId, ct);
            if (viaje.Estado is EstadoViaje.Aprobado or EstadoViaje.Saldado)
            {
                throw new ReglaDeNegocioException(StatusCodes.Status409Conflict, "El viaje ya fue aprobado.");
            }
            if (viaje.Planilla is null || viaje.Traslados.Count == 0)
            {
                throw new ReglaDeNegocioException(StatusCodes.Status422UnprocessableEntity,
                    "El viaje debe tener una planilla guardada y al menos un traslado registrado para poder aprobarse.");
            }
            // Solo las planillas que llegan de la app quedan en Pendiente (borrador del OCR): alguien tiene
            // que revisarlas y guardarlas con el procesador de planillas antes de aprobar.
            if (viaje.Planilla.EstadoRevision == EstadoRevision.Pendiente)
            {
                throw new ReglaDeNegocioException(StatusCodes.Status422UnprocessableEntity, MensajePlanillaSinRevisar);
            }
            // H04: el viaje se cierra con la fecha final de la planilla revisada. Si no cabe en el viaje, se
            // responde 422 antes de escribir nada (sin esto, el CHECK de la base de datos respondía 500).
            var erroresFechas = FechasPlanilla.Validar(viaje.Planilla.FechaInicial, viaje.Planilla.FechaFinal, viaje.FechaInicio,
                FechaNegocio.Hoy(_reloj), "aprobar");
            if (erroresFechas.Count > 0)
            {
                throw new ReglaDeNegocioException(StatusCodes.Status422UnprocessableEntity, erroresFechas[0].Mensaje,
                    new Dictionary<string, object?> { ["errors"] = FechasPlanilla.PorCampo(erroresFechas) });
            }
            fechaFinApp = viaje.FechaFin;

            anticipoTraslados = CalculadoraLiquidacion.Redondear(viaje.Traslados.Sum(t => t.Valor));
            // Modo Soportes (fase 3): el soporte manda. El saldo es el calculado por la conciliación y la
            // planilla queda solo como declarado. Modo Planilla: como en la fase 1.
            saldoViaje = viaje.ModoLiquidacion == ModoLiquidacion.Soportes
                ? (await _conciliacion.CalcularAsync(viaje.Id, viaje.Flete, ct)).SaldoViajeCalculado
                : CuentaConductorCalculos.SaldoViaje(viaje.Planilla.TotalGastos, anticipoTraslados);
            return NuevoMovimiento(conductorId, TipoMovimientoSaldo.CierreViaje, saldoViaje, saldoAnterior.Valor,
                viaje.Planilla.FechaFinal, null, viajeId, null, usuarioId);
        },
            cancellationToken,
            antesDeGuardar: async ct =>
            {
                if (viaje.ModoLiquidacion == ModoLiquidacion.Soportes)
                {
                    await ValidarAlertasAsync(viaje, aprobacion ?? new AprobacionViaje(false, null), ct);
                    // Fase 3, bloque 4: en la misma transacción queda marcado; el expediente se genera al
                    // confirmar y, si falla, la tarea de reintentos lo vuelve a intentar.
                    viaje.ExpedientePendiente = true;
                }
                viaje.SaldoViaje = saldoViaje;
                // La planilla revisada prevalece sobre la fecha que puso el conductor en la app.
                viaje.FechaFin = viaje.Planilla!.FechaFinal;
                // Provisional: si la compensación deja la partida en 0, la sincronización la sube a Saldado.
                viaje.Estado = EstadoViaje.Aprobado;
                viaje.AprobadoPorUsuarioId = usuarioId;
                viaje.AprobadoEn = ahora;
            },
            // viaje sigue siendo la misma instancia rastreada: SincronizarEstadosViajesAsync ya actualizó
            // su Estado (a Saldado) si la compensación dejó la partida en 0.
            auditar: _ => _auditoria.Registrar(AccionesAuditoria.ViajeCerrado, true, usuarioId, "Viaje", viajeId.ToString(),
                new { viajeId, saldoViaje, estado = viaje.Estado.ToString(), modo = viaje.ModoLiquidacion.ToString(),
                    semaforo = viaje.Semaforo.ToString(), justificacion = viaje.JustificacionAprobacion,
                    fechaFin = viaje.FechaFin, fechaFinApp }));

        return new CierreViajeResultado(saldoViaje, viaje.Estado, anticipoTraslados, viaje.Planilla!.Anticipo);
    }

    public async Task<MovimientoSaldo> ReabrirViajeAsync(int viajeId, string motivo, Guid? usuarioId, CancellationToken cancellationToken = default)
    {
        var conductorId = await ConductorDelViajeAsync(viajeId, cancellationToken);
        Viaje viaje = null!;
        MovimientoSaldo cierre = null!;

        var movimiento = await EjecutarAsync(conductorId, [viajeId], async (saldoAnterior, ct) =>
        {
            // Con el conductor y el viaje tomados: el estado y los pagos no cambian hasta confirmar.
            viaje = await _db.Viajes.FirstAsync(v => v.Id == viajeId, ct);
            if (viaje.Estado is not (EstadoViaje.Aprobado or EstadoViaje.Saldado))
            {
                throw new ReglaDeNegocioException(StatusCodes.Status409Conflict, "El viaje no está aprobado; no hay nada que reabrir.");
            }
            if (await _db.PagosSaldo.AnyAsync(p => p.ViajeId == viajeId, ct))
            {
                throw new ReglaDeNegocioException(StatusCodes.Status409Conflict, "El viaje ya tiene pagos registrados; no se puede reabrir.");
            }
            cierre = await _db.MovimientosSaldo.AsNoTracking()
                .Where(m => m.ViajeId == viajeId && m.Tipo == TipoMovimientoSaldo.CierreViaje)
                .OrderByDescending(m => m.Id)
                .FirstOrDefaultAsync(ct)
                ?? throw new ReglaDeNegocioException(StatusCodes.Status409Conflict, "No se encontró el cierre del viaje a revertir.");

            // Con la compensación FIFO el ViajeId del pago no decide a qué partida se aplica: cualquier
            // pago posterior al cierre pudo haberlo saldado.
            var idCierre = cierre.Id;
            var hayPagosPosteriores = await _db.MovimientosSaldo.AsNoTracking().AnyAsync(m =>
                m.ConductorId == conductorId
                && m.Id > idCierre
                && (m.Tipo == TipoMovimientoSaldo.PagoEmpresa || m.Tipo == TipoMovimientoSaldo.DescuentoNomina), ct);
            if (hayPagosPosteriores)
            {
                throw new ReglaDeNegocioException(StatusCodes.Status409Conflict,
                    "Hay pagos registrados después de la aprobación de este viaje; no se puede reabrir. Registra un ajuste si hace falta corregir.");
            }
            var justificacion = $"Reversión del cierre del viaje #{viajeId} (movimiento #{cierre.Id}): {motivo}";
            return NuevoMovimiento(conductorId, TipoMovimientoSaldo.Ajuste, -cierre.Valor, saldoAnterior.Valor,
                DateOnly.FromDateTime(_reloj.GetUtcNow().UtcDateTime), justificacion, viajeId, null, usuarioId);
        },
            cancellationToken,
            antesDeGuardar: ct =>
            {
                viaje.Estado = EstadoViaje.Abierto;
                viaje.SaldoViaje = null;
                viaje.AprobadoEn = null;
                viaje.AprobadoPorUsuarioId = null;
                // La próxima aprobación decide de nuevo; los expedientes ya generados se conservan.
                viaje.JustificacionAprobacion = null;
                viaje.ExpedientePendiente = false;
                return Task.CompletedTask;
            },
            auditar: _ => _auditoria.Registrar(AccionesAuditoria.ViajeReabierto, true, usuarioId, "Viaje", viajeId.ToString(),
                new { viajeId, motivo, movimientoCierreId = cierre.Id }));
        return movimiento;
    }

    /// <summary>El conductor de un viaje no cambia nunca: se lee sin bloqueo para tomarlo primero. 404 si el viaje no existe.</summary>
    private async Task<int> ConductorDelViajeAsync(int viajeId, CancellationToken ct) =>
        await _db.Viajes.AsNoTracking().Where(v => v.Id == viajeId).Select(v => (int?)v.ConductorId).FirstOrDefaultAsync(ct)
            ?? throw new ReglaDeNegocioException(StatusCodes.Status404NotFound, "El viaje no existe.");

    public async Task<MovimientoSaldo> RegistrarPagoAsync(
        int conductorId, int? viajeId, TipoPago tipo, decimal valor, DateOnly fecha,
        string? quincena, string? medio, string? nota, Guid? usuarioId, CancellationToken cancellationToken = default)
    {
        if (valor <= 0m)
        {
            throw new ReglaDeNegocioException(StatusCodes.Status422UnprocessableEntity, "El valor del pago debe ser mayor que cero.");
        }

        var valorRedondeado = CalculadoraLiquidacion.Redondear(valor);
        var valorConSigno = CuentaConductorCalculos.ValorConSigno(tipo, valor);
        var ahora = _reloj.GetUtcNow().UtcDateTime;

        var pago = new PagoSaldo
        {
            ConductorId = conductorId,
            ViajeId = viajeId,
            Tipo = tipo,
            Valor = valorRedondeado,
            Fecha = fecha,
            Quincena = quincena,
            Medio = medio,
            Nota = nota,
            RegistradoPorUsuarioId = usuarioId,
            CreadoEn = ahora,
        };

        var movimiento = await EjecutarAsync(conductorId, viajeId is { } v ? [v] : [], async (saldoAnterior, ct) =>
        {
            if (viajeId is { } idViaje)
            {
                var conductorDelViaje = await _db.Viajes.AsNoTracking()
                    .Where(v => v.Id == idViaje)
                    .Select(v => (int?)v.ConductorId)
                    .FirstOrDefaultAsync(ct);
                if (conductorDelViaje != conductorId)
                {
                    throw new ReglaDeNegocioException(StatusCodes.Status422UnprocessableEntity,
                        "El viaje indicado no existe o no pertenece a este conductor.");
                }
            }

            _db.PagosSaldo.Add(pago);
            await _db.SaveChangesAsync(ct); // asigna pago.Id, que necesita el movimiento
            var tipoMovimiento = tipo == TipoPago.PagoEmpresa ? TipoMovimientoSaldo.PagoEmpresa : TipoMovimientoSaldo.DescuentoNomina;
            return NuevoMovimiento(conductorId, tipoMovimiento, valorConSigno, saldoAnterior.Valor, fecha, null, viajeId, pago.Id, usuarioId);
        }, cancellationToken,
            auditar: m => _auditoria.Registrar(AccionesAuditoria.PagoRegistrado, true, usuarioId, "PagoSaldo", pago.Id.ToString(),
                new { conductorId, viajeId, tipo = tipo.ToString(), valor = valorRedondeado, saldoResultante = m.SaldoResultante }));
        return movimiento;
    }

    public async Task<MovimientoSaldo> RegistrarAjusteAsync(
        int conductorId, decimal valor, string justificacion, Guid? usuarioId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(justificacion))
        {
            throw new ReglaDeNegocioException(StatusCodes.Status422UnprocessableEntity, "El ajuste exige una justificación.");
        }

        var ahora = _reloj.GetUtcNow().UtcDateTime;
        var movimiento = await EjecutarAsync(conductorId, [], (saldoAnterior, ct) =>
            Task.FromResult(NuevoMovimiento(conductorId, TipoMovimientoSaldo.Ajuste, valor, saldoAnterior.Valor,
                DateOnly.FromDateTime(ahora), justificacion, null, null, usuarioId)),
            cancellationToken,
            auditar: m => _auditoria.Registrar(AccionesAuditoria.AjusteRegistrado, true, usuarioId, "Conductor", conductorId.ToString(),
                new { conductorId, valor = m.Valor, saldoResultante = m.SaldoResultante }));
        return movimiento;
    }

    public async Task<decimal> ObtenerSaldoAsync(int conductorId, CancellationToken cancellationToken = default) =>
        (await UltimoMovimientoAsync(conductorId, cancellationToken)).Valor;

    public async Task<IReadOnlyDictionary<int, decimal>> ObtenerSaldosAsync(CancellationToken cancellationToken = default) =>
        await _db.Conductores.AsNoTracking()
            .Select(c => new
            {
                c.Id,
                Saldo = _db.MovimientosSaldo.Where(m => m.ConductorId == c.Id)
                    .OrderByDescending(m => m.Id).Select(m => (decimal?)m.SaldoResultante).FirstOrDefault(),
            })
            .Where(x => x.Saldo != null)
            .ToDictionaryAsync(x => x.Id, x => x.Saldo!.Value, cancellationToken);

    public async Task<(IReadOnlyList<MovimientoSaldo> Items, int TotalCount)> ObtenerMovimientosAsync(
        int conductorId, int pagina, int tamano, CancellationToken cancellationToken = default)
    {
        var query = _db.MovimientosSaldo.AsNoTracking().Where(m => m.ConductorId == conductorId);
        var total = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderByDescending(m => m.Id)
            .Skip((pagina - 1) * tamano)
            .Take(tamano)
            .ToListAsync(cancellationToken);
        return (items, total);
    }

    public async Task<IReadOnlyList<PartidaCuenta>> ObtenerPartidasPendientesAsync(int conductorId, CancellationToken cancellationToken = default)
    {
        var movimientos = await _db.MovimientosSaldo.AsNoTracking().Where(m => m.ConductorId == conductorId).ToListAsync(cancellationToken);
        return CompensacionCuenta.Calcular(movimientos).Where(p => p.Pendiente != 0m).OrderBy(p => p.CreadoEn).ToList();
    }

    public async Task<decimal?> ObtenerPendienteViajeAsync(int viajeId, CancellationToken cancellationToken = default)
    {
        var conductorId = await _db.Viajes.AsNoTracking().Where(v => v.Id == viajeId).Select(v => v.ConductorId).FirstOrDefaultAsync(cancellationToken);
        var movimientos = await _db.MovimientosSaldo.AsNoTracking().Where(m => m.ConductorId == conductorId).ToListAsync(cancellationToken);
        var partida = CompensacionCuenta.Calcular(movimientos).LastOrDefault(p => p.ViajeId == viajeId);
        return partida?.Pendiente;
    }

    public const string MensajeAlertasAbiertas = "El viaje tiene alertas abiertas. Decídelas (aceptar o rechazar) antes de aprobarlo.";
    public const string MensajeRojoSoloAdministrador = "El viaje está en rojo: solo un Administrador puede aprobarlo.";
    public const string MensajeRojoSinJustificacion = "El viaje está en rojo: aprobarlo exige una justificación.";

    /// <summary>
    /// Fase 3: con las alertas reevaluadas en esta misma transacción (y el viaje bloqueado), no se
    /// aprueba con alertas abiertas; en rojo, solo un Administrador y con justificación, que se guarda
    /// en el viaje y en la auditoría.
    /// </summary>
    private async Task ValidarAlertasAsync(Viaje viaje, AprobacionViaje aprobacion, CancellationToken ct)
    {
        await _alertas.ReevaluarAsync(viaje.Id, ct);
        var abiertas = await _db.AlertasViaje.AsNoTracking()
            // A18 (cargado por la oficina) es informativa: se ve en el viaje pero no impide aprobarlo.
            .Where(a => a.ViajeId == viaje.Id && a.Estado == EstadoAlerta.Abierta && a.Codigo != MotorAlertas.A18)
            .OrderByDescending(a => a.Nivel).ThenBy(a => a.Codigo).ThenBy(a => a.Id)
            .Select(a => new { a.Id, a.Codigo, Nivel = a.Nivel.ToString(), a.Detalle, a.SoporteId })
            .ToListAsync(ct);
        if (abiertas.Count > 0)
        {
            throw new ReglaDeNegocioException(StatusCodes.Status422UnprocessableEntity, MensajeAlertasAbiertas,
                new Dictionary<string, object?> { ["alertasAbiertas"] = abiertas });
        }
        if (viaje.Semaforo != Semaforo.Rojo) return;
        if (!aprobacion.EsAdministrador)
        {
            throw new ReglaDeNegocioException(StatusCodes.Status403Forbidden, MensajeRojoSoloAdministrador);
        }
        if (string.IsNullOrWhiteSpace(aprobacion.Justificacion))
        {
            throw new ReglaDeNegocioException(StatusCodes.Status422UnprocessableEntity, MensajeRojoSinJustificacion);
        }
        viaje.JustificacionAprobacion = aprobacion.Justificacion.Trim();
    }

    private readonly record struct SaldoAnterior(decimal Valor, bool TieneMovimientos);

    private async Task<SaldoAnterior> UltimoMovimientoAsync(int conductorId, CancellationToken cancellationToken)
    {
        var ultimo = await _db.MovimientosSaldo.AsNoTracking()
            .Where(m => m.ConductorId == conductorId)
            .OrderByDescending(m => m.Id)
            .Select(m => (decimal?)m.SaldoResultante)
            .FirstOrDefaultAsync(cancellationToken);
        return new SaldoAnterior(ultimo ?? 0m, ultimo is not null);
    }

    private static MovimientoSaldo NuevoMovimiento(
        int conductorId, TipoMovimientoSaldo tipo, decimal valor, decimal saldoAnterior, DateOnly fechaCorte,
        string? justificacion, int? viajeId, int? pagoSaldoId, Guid? usuarioId) => new()
    {
        ConductorId = conductorId,
        ViajeId = viajeId,
        PagoSaldoId = pagoSaldoId,
        Tipo = tipo,
        Valor = CalculadoraLiquidacion.Redondear(valor),
        SaldoResultante = CuentaConductorCalculos.SaldoResultante(saldoAnterior, valor),
        FechaCorte = fechaCorte,
        Justificacion = justificacion,
        CreadoPorUsuarioId = usuarioId,
    };

    /// <summary>
    /// Transacción + orden único de bloqueo (<see cref="BloqueoViaje"/>): el conductor, después los
    /// viajes que la operación cambia y los aprobados o saldados del conductor (la compensación puede
    /// cambiar su estado), en orden de id. Con eso tomado lee el último saldo,
    /// deja que <paramref name="construirMovimiento"/> decida el movimiento (o lance la regla de
    /// negocio que corresponda), lo inserta, sincroniza el estado de los viajes del conductor según
    /// la compensación resultante y hace commit. <paramref name="antesDeGuardar"/> permite aplicar
    /// cambios adicionales (p. ej. el estado del viaje que originó el movimiento) en la misma transacción.
    /// </summary>
    private async Task<MovimientoSaldo> EjecutarAsync(
        int conductorId,
        IReadOnlyCollection<int> viajes,
        Func<SaldoAnterior, CancellationToken, Task<MovimientoSaldo>> construirMovimiento,
        CancellationToken cancellationToken,
        Func<CancellationToken, Task>? antesDeGuardar = null,
        Action<MovimientoSaldo>? auditar = null)
    {
        // Si ya hay una transacción (la abre el filtro de idempotencia, H39), se usa y la confirma quien la abrió.
        var propia = _db.Database.CurrentTransaction is null;
        await using var transaccion = propia ? await _db.Database.BeginTransactionAsync(cancellationToken) : null;

        if (!await _bloqueo.TomarConductorAsync(conductorId, cancellationToken))
        {
            throw new ReglaDeNegocioException(StatusCodes.Status404NotFound, "El conductor no existe.");
        }
        // Con el conductor tomado, el estado de sus viajes ya no cambia: toda operación que lo cambia
        // toma antes al conductor. Un viaje de otro conductor no se toma (el pago responde 422).
        var aprobados = await _db.Viajes.AsNoTracking()
            .Where(v => v.ConductorId == conductorId && (v.Estado == EstadoViaje.Aprobado || v.Estado == EstadoViaje.Saldado))
            .Select(v => v.Id).ToListAsync(cancellationToken);
        await _bloqueo.TomarAsync(conductorId, aprobados.Concat(viajes), cancellationToken);

        var saldoAnterior = await UltimoMovimientoAsync(conductorId, cancellationToken);
        var movimiento = await construirMovimiento(saldoAnterior, cancellationToken);

        if (antesDeGuardar is not null)
        {
            await antesDeGuardar(cancellationToken);
        }

        _db.MovimientosSaldo.Add(movimiento);
        // Saldo inicial, cierre (aprobar), reapertura, pagos y ajustes cambian lo que el conductor ve:
        // la publicación se encola en la misma transacción que el movimiento.
        Outbox.Encolar(_db, conductorId, $"Movimiento{movimiento.Tipo}", _reloj.GetUtcNow().UtcDateTime);
        await _db.SaveChangesAsync(cancellationToken);

        await SincronizarEstadosViajesAsync(conductorId, cancellationToken);

        // Fase 3: un movimiento cambia la partida y el saldo de los viajes (A03, A13). Se reevalúan,
        // en esta misma transacción, el viaje del movimiento y los aprobados del conductor en modo Soportes.
        var aReevaluar = await _db.Viajes.AsNoTracking()
            .Where(v => v.ConductorId == conductorId && v.ModoLiquidacion == ModoLiquidacion.Soportes
                && (v.Estado == EstadoViaje.Aprobado || v.Id == movimiento.ViajeId))
            .Select(v => v.Id).ToListAsync(cancellationToken);
        foreach (var viajeId in aReevaluar)
        {
            await _alertas.ReevaluarAsync(viajeId, cancellationToken);
        }

        // Fase 3, bloque 7: la auditoría del movimiento va en esta misma transacción.
        if (auditar is not null)
        {
            auditar(movimiento);
            await _db.SaveChangesAsync(cancellationToken);
        }

        if (transaccion is not null) await transaccion.CommitAsync(cancellationToken);
        return movimiento;
    }

    /// <summary>
    /// Tras cada movimiento, recalcula la compensación y pone en Saldado los viajes (Aprobado o
    /// Saldado) cuya partida CierreViaje quedó en 0, o los regresa a Aprobado si volvió a quedar
    /// pendiente (p. ej. por una reversión de otro viaje que libera cola). Los viajes Abiertos o
    /// EnRevision no tienen partida y no se tocan aquí.
    /// </summary>
    private async Task SincronizarEstadosViajesAsync(int conductorId, CancellationToken cancellationToken)
    {
        var movimientos = await _db.MovimientosSaldo.AsNoTracking().Where(m => m.ConductorId == conductorId).ToListAsync(cancellationToken);
        var pendientePorViaje = CompensacionCuenta.Calcular(movimientos)
            .Where(p => p.ViajeId is not null)
            .ToDictionary(p => p.ViajeId!.Value, p => p.Pendiente);

        var viajes = await _db.Viajes
            .Where(v => v.ConductorId == conductorId && (v.Estado == EstadoViaje.Aprobado || v.Estado == EstadoViaje.Saldado))
            .ToListAsync(cancellationToken);

        var cambios = false;
        foreach (var viaje in viajes)
        {
            if (!pendientePorViaje.TryGetValue(viaje.Id, out var pendiente)) continue;
            var nuevoEstado = pendiente == 0m ? EstadoViaje.Saldado : EstadoViaje.Aprobado;
            if (viaje.Estado != nuevoEstado)
            {
                viaje.Estado = nuevoEstado;
                // La publicación hacia SharePoint deja de incluir los viajes saldados hace más de 30 días.
                viaje.SaldadoEn = nuevoEstado == EstadoViaje.Saldado ? _reloj.GetUtcNow().UtcDateTime : null;
                cambios = true;
            }
        }
        if (cambios)
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
    }
}
