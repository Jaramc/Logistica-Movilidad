using LogisticaBackend.Configuration;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Domain.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LogisticaBackend.Services;

/// <summary>Un cambio de estado auditado: una alerta que se resolvió sola o una que volvió a abrirse.</summary>
public sealed record CambioAlerta(string Accion, AlertaViaje Alerta, string EstadoAnterior, object? Detalle = null);

public interface IReevaluadorAlertas
{
    /// <summary>
    /// Evalúa el motor con lo que hay en la base (incluido lo guardado, sin confirmar, en la
    /// transacción actual) y aplica el resultado a las alertas del viaje:
    /// clave nueva → Abierta; clave que desaparece (abierta o decidida) → Resuelta, conservando la
    /// decisión; clave decidida con los mismos valores → conserva la decisión; con otros valores →
    /// Abierta. Exige una transacción abierta: bloquea la fila del viaje para que dos reevaluaciones
    /// no choquen. Guarda los cambios y su auditoría en esa misma transacción. Devuelve lo auditado.
    /// </summary>
    Task<IReadOnlyList<CambioAlerta>> ReevaluarAsync(int viajeId, CancellationToken cancellationToken = default);

    /// <summary>Crea una alerta de evento (A15) si esa clave no existe. Exige una transacción abierta.</summary>
    Task RegistrarEventoAsync(int viajeId, AlertaEvaluada alerta, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ejecuta <paramref name="operacion"/> (que guarda sus cambios) y la reevaluación del viaje en
    /// una sola transacción. Si ya hay una transacción abierta, la usa y no la confirma.
    /// </summary>
    Task EnTransaccionAsync(int viajeId, Func<Task> operacion, CancellationToken cancellationToken = default);
}

public sealed class ReevaluadorAlertas(
    AppDbContext db,
    IConciliacionService conciliacion,
    IAuditoriaService auditoria,
    IOptions<AlertasOptions> opciones,
    TimeProvider reloj) : IReevaluadorAlertas
{
    public async Task<IReadOnlyList<CambioAlerta>> ReevaluarAsync(int viajeId, CancellationToken cancellationToken = default)
    {
        await BloquearViajeAsync(viajeId, cancellationToken);
        var contexto = await ContextoAsync(viajeId, cancellationToken);
        var vigentes = contexto is null ? [] : MotorAlertas.Evaluar(contexto);
        var existentes = await db.AlertasViaje.Where(a => a.ViajeId == viajeId).ToListAsync(cancellationToken);
        var porClave = existentes.ToDictionary(a => a.Clave, StringComparer.Ordinal);
        var ahora = reloj.GetUtcNow().UtcDateTime;
        var cambios = new List<CambioAlerta>();

        foreach (var v in vigentes)
        {
            var hash = v.ValoresHash;
            if (!porClave.TryGetValue(v.Clave, out var alerta))
            {
                db.AlertasViaje.Add(Nueva(viajeId, v, ahora));
                continue;
            }

            switch (alerta.Estado)
            {
                case EstadoAlerta.Abierta:
                    Actualizar(alerta, v, hash, ahora);
                    break;
                case EstadoAlerta.Resuelta:
                    // La regla volvió a dispararse: se reabre la misma fila (la clave es única), sin la
                    // decisión que tuviera; esa queda en la auditoría.
                    Reabrir(alerta, v, hash, ahora, cambios);
                    break;
                default: // Aceptada o Rechazada
                    if (alerta.ValoresHash == hash) break; // mismos valores: la decisión se conserva
                    Reabrir(alerta, v, hash, ahora, cambios);
                    break;
            }
        }

        var clavesVigentes = vigentes.Select(v => v.Clave).ToHashSet(StringComparer.Ordinal);
        // Abierta, Aceptada o Rechazada: pasa a Resuelta. Una decidida conserva DecididaPor, DecididaEn y Comentario.
        foreach (var alerta in existentes.Where(a => a.Estado != EstadoAlerta.Resuelta
                     && !clavesVigentes.Contains(a.Clave) && !MotorAlertas.CodigosDeEvento.Contains(a.Codigo)))
        {
            cambios.Add(new CambioAlerta(AccionesAuditoria.AlertaResuelta, alerta, alerta.Estado.ToString()));
            alerta.Estado = EstadoAlerta.Resuelta;
            alerta.ActualizadaEn = ahora;
        }

        // Ids de las alertas que se reabren o resuelven: ya existen; se guardan primero los cambios.
        await db.SaveChangesAsync(cancellationToken);
        foreach (var c in cambios)
        {
            db.Auditoria.Add(auditoria.Crear(c.Accion, true, null, "AlertaViaje", c.Alerta.Id.ToString(),
                new { viajeId, clave = c.Alerta.Clave, codigo = c.Alerta.Codigo, estadoAnterior = c.EstadoAnterior, detalle = c.Detalle }));
        }
        if (cambios.Count > 0) await db.SaveChangesAsync(cancellationToken);
        return cambios;
    }

    public async Task RegistrarEventoAsync(int viajeId, AlertaEvaluada alerta, CancellationToken cancellationToken = default)
    {
        await BloquearViajeAsync(viajeId, cancellationToken);
        if (await db.AlertasViaje.AnyAsync(a => a.ViajeId == viajeId && a.Clave == alerta.Clave, cancellationToken)) return;
        db.AlertasViaje.Add(Nueva(viajeId, alerta, reloj.GetUtcNow().UtcDateTime));
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task EnTransaccionAsync(int viajeId, Func<Task> operacion, CancellationToken cancellationToken = default)
    {
        var propia = db.Database.CurrentTransaction is null;
        await using var transaccion = propia ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await operacion();
        await ReevaluarAsync(viajeId, cancellationToken);
        if (transaccion is not null) await transaccion.CommitAsync(cancellationToken); // si no, la confirma quien la abrió
    }

    // ------------------------------------------------------------------ auxiliares

    private async Task BloquearViajeAsync(int viajeId, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("La reevaluación de alertas debe correr dentro de una transacción.");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM viajes WHERE id = {viajeId} FOR UPDATE", ct);
    }

    private async Task<ContextoAlertas?> ContextoAsync(int viajeId, CancellationToken ct)
    {
        var viaje = await db.Viajes.AsNoTracking()
            .Where(v => v.Id == viajeId)
            .Select(v => new { v.Id, v.ConductorId, v.ModoLiquidacion, v.Estado, v.FechaInicio, v.FechaFin, v.Flete })
            .FirstOrDefaultAsync(ct);
        if (viaje is null) return null;
        if (viaje.ModoLiquidacion != ModoLiquidacion.Soportes)
            return new ContextoAlertas(viaje.Id, viaje.ModoLiquidacion, viaje.FechaInicio, viaje.FechaFin, FechaNegocio.Hoy(reloj),
                ConciliacionViaje.Calcular(new EntradaConciliacion([], [], [], [], 0m, 0m, RedondeoPorcentaje.Abajo)), 0m, [],
                new ReglasAlertas(opciones.Value.UmbralRojo));

        var resultado = await conciliacion.CalcularAsync(viaje.Id, viaje.Flete, ct);
        var soportes = await db.Soportes.AsNoTracking()
            .Where(s => s.ViajeId == viajeId)
            .Select(s => new SoporteParaAlertas(s.Id, s.Tipo, s.Estado, s.FechaFactura, s.NitProveedor, s.DvProveedor,
                s.NombreVendedor != null && s.NombreVendedor.Trim() != "", s.DocumentoVendedor != null && s.DocumentoVendedor.Trim() != ""))
            .ToListAsync(ct);

        return new ContextoAlertas(viaje.Id, viaje.ModoLiquidacion, viaje.FechaInicio, viaje.FechaFin, FechaNegocio.Hoy(reloj),
            resultado, await SaldoAnteriorAsync(viaje.Id, viaje.ConductorId, viaje.Estado, ct), soportes,
            new ReglasAlertas(opciones.Value.UmbralRojo));
    }

    /// <summary>
    /// Saldo de la cuenta antes del cierre de este viaje: si está aprobado, el que había justo antes
    /// de su CierreViaje; si no, el saldo actual del conductor.
    /// </summary>
    private async Task<decimal> SaldoAnteriorAsync(int viajeId, int conductorId, EstadoViaje estado, CancellationToken ct)
    {
        if (estado is EstadoViaje.Aprobado or EstadoViaje.Saldado)
        {
            var cierre = await db.MovimientosSaldo.AsNoTracking()
                .Where(m => m.ViajeId == viajeId && m.Tipo == TipoMovimientoSaldo.CierreViaje)
                .OrderByDescending(m => m.Id)
                .Select(m => new { m.SaldoResultante, m.Valor })
                .FirstOrDefaultAsync(ct);
            if (cierre is not null) return cierre.SaldoResultante - cierre.Valor;
        }
        return await db.MovimientosSaldo.AsNoTracking()
            .Where(m => m.ConductorId == conductorId)
            .OrderByDescending(m => m.Id)
            .Select(m => (decimal?)m.SaldoResultante)
            .FirstOrDefaultAsync(ct) ?? 0m;
    }

    private static AlertaViaje Nueva(int viajeId, AlertaEvaluada v, DateTime ahora) => new()
    {
        ViajeId = viajeId,
        SoporteId = v.SoporteId,
        Codigo = v.Codigo,
        Clave = v.Clave,
        Nivel = v.Nivel,
        Detalle = v.Detalle,
        ValoresHash = v.ValoresHash,
        Estado = EstadoAlerta.Abierta,
        CreadaEn = ahora,
        ActualizadaEn = ahora,
    };

    private static void Reabrir(AlertaViaje alerta, AlertaEvaluada v, string hash, DateTime ahora, List<CambioAlerta> cambios)
    {
        cambios.Add(new CambioAlerta(AccionesAuditoria.AlertaReabierta, alerta, alerta.Estado.ToString(),
            alerta.DecididaEn is null ? null : new { decisionAnterior = new { alerta.DecididaPor, alerta.DecididaEn, alerta.Comentario } }));
        Actualizar(alerta, v, hash, ahora);
        alerta.Estado = EstadoAlerta.Abierta;
        alerta.ActualizadaEn = ahora;
        alerta.DecididaPor = null;
        alerta.DecididaEn = null;
        alerta.Comentario = null;
    }

    private static void Actualizar(AlertaViaje alerta, AlertaEvaluada v, string hash, DateTime ahora)
    {
        if (alerta.Nivel == v.Nivel && alerta.Detalle == v.Detalle && alerta.ValoresHash == hash && alerta.SoporteId == v.SoporteId) return;
        alerta.Nivel = v.Nivel;
        alerta.Detalle = v.Detalle;
        alerta.ValoresHash = hash;
        alerta.SoporteId = v.SoporteId;
        alerta.ActualizadaEn = ahora;
    }
}
