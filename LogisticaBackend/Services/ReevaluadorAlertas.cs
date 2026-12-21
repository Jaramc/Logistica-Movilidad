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
    /// Abierta. Exige que quien llama ya haya tomado el conductor y el viaje con <see cref="BloqueoViaje"/>
    /// (orden único, docs/bloqueos.md). Guarda los cambios y su auditoría en esa misma transacción.
    /// Devuelve lo auditado.
    /// </summary>
    Task<IReadOnlyList<CambioAlerta>> ReevaluarAsync(int viajeId, CancellationToken cancellationToken = default);

    /// <summary>Crea una alerta de evento (A15) si esa clave no existe. Exige el viaje tomado con <see cref="BloqueoViaje"/>.</summary>
    Task RegistrarEventoAsync(int viajeId, AlertaEvaluada alerta, CancellationToken cancellationToken = default);

    /// <summary>
    /// Abre la transacción, toma el conductor y el viaje (<see cref="BloqueoViaje"/>) y solo después
    /// ejecuta <paramref name="operacion"/>, que carga lo que necesita, revisa el estado y guarda sus
    /// cambios. Si la operación devuelve true, reevalúa las alertas del viaje y confirma; si devuelve
    /// false, no se guarda nada. Si ya hay una transacción abierta, la usa y no la confirma.
    /// </summary>
    Task<bool> EnTransaccionAsync(int viajeId, Func<Task<bool>> operacion, CancellationToken cancellationToken = default);
}

public sealed class ReevaluadorAlertas(
    AppDbContext db,
    BloqueoViaje bloqueo,
    IConciliacionService conciliacion,
    IAuditoriaService auditoria,
    IOptions<AlertasOptions> opciones,
    IOptions<EmpresaOptions> empresa,
    TimeProvider reloj) : IReevaluadorAlertas
{
    /// <summary>Fila del cruce de fotos por dHash (A05), con lo que se leyó del otro soporte (H15).</summary>
    private sealed class ParSimilar
    {
        public int Soporte { get; set; }
        public int Otro { get; set; }
        public int OtroViaje { get; set; }
        public decimal? OtroValor { get; set; }
        public DateOnly? OtraFecha { get; set; }
        public string? OtroNumero { get; set; }
        public bool OtroSinLeer { get; set; }
    }

    public async Task<IReadOnlyList<CambioAlerta>> ReevaluarAsync(int viajeId, CancellationToken cancellationToken = default)
    {
        ExigirBloqueo(viajeId);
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

        // Semáforo: de las alertas tal como quedan (las nuevas están abiertas). Solo se escribe si cambió,
        // y sobre la instancia rastreada si quien llama ya tiene el viaje: así su xmin sigue al día.
        var semaforo = SemaforoViaje.Calcular(existentes.Select(a => (a.Nivel, a.Estado))
            .Concat(db.ChangeTracker.Entries<AlertaViaje>().Where(e => e.State == EntityState.Added && e.Entity.ViajeId == viajeId)
                .Select(e => (e.Entity.Nivel, e.Entity.Estado))));
        if (await db.Viajes.FindAsync([viajeId], cancellationToken) is { } viaje && viaje.Semaforo != semaforo)
        {
            viaje.Semaforo = semaforo;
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
        ExigirBloqueo(viajeId);
        if (await db.AlertasViaje.AnyAsync(a => a.ViajeId == viajeId && a.Clave == alerta.Clave, cancellationToken)) return;
        db.AlertasViaje.Add(Nueva(viajeId, alerta, reloj.GetUtcNow().UtcDateTime));
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> EnTransaccionAsync(int viajeId, Func<Task<bool>> operacion, CancellationToken cancellationToken = default)
    {
        var propia = db.Database.CurrentTransaction is null;
        await using var transaccion = propia ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        // Si el viaje no existe no se toma nada: la operación lo encuentra y responde 404.
        var existe = await bloqueo.TomarViajeAsync(viajeId, cancellationToken) is not null;
        if (!await operacion()) return false; // sin confirmar: al salir se revierte
        if (existe) await ReevaluarAsync(viajeId, cancellationToken);
        if (transaccion is not null) await transaccion.CommitAsync(cancellationToken); // si no, la confirma quien la abrió
        return true;
    }

    // ------------------------------------------------------------------ auxiliares

    /// <summary>El viaje ya está tomado por quien llama (orden único): aquí solo se comprueba.</summary>
    private void ExigirBloqueo(int viajeId)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("La reevaluación de alertas debe correr dentro de una transacción.");
        bloqueo.ExigirViaje(viajeId);
    }

    private async Task<ContextoAlertas?> ContextoAsync(int viajeId, CancellationToken ct)
    {
        var viaje = await db.Viajes.AsNoTracking()
            .Where(v => v.Id == viajeId)
            // H04 (A06): el viaje se cierra con la fecha final de la planilla revisada, que prevalece sobre la
            // que puso el conductor en la app. Mientras la planilla sea un borrador, cuenta la de la app.
            .Select(v => new { v.Id, v.ConductorId, v.ModoLiquidacion, v.Estado, v.FechaInicio, v.Flete,
                FechaFin = v.Planilla != null && v.Planilla.EstadoRevision != EstadoRevision.Pendiente ? v.Planilla.FechaFinal : v.FechaFin })
            .FirstOrDefaultAsync(ct);
        if (viaje is null) return null;
        if (viaje.ModoLiquidacion != ModoLiquidacion.Soportes)
            return new ContextoAlertas(viaje.Id, viaje.ModoLiquidacion, viaje.FechaInicio, viaje.FechaFin, FechaNegocio.Hoy(reloj),
                ConciliacionViaje.Calcular(new EntradaConciliacion([], [], [], [], 0m, 0m, RedondeoPorcentaje.Abajo)), 0m, [],
                new ReglasAlertas(opciones.Value.UmbralRojo));

        var resultado = await conciliacion.CalcularAsync(viaje.Id, viaje.Flete, ct);
        var duplicados = await DuplicadosAsync(viajeId, ct);
        var similares = await SimilaresAsync(viajeId, ct);
        var soportes = (await db.Soportes.AsNoTracking()
            .Where(s => s.ViajeId == viajeId)
            .Select(s => new SoporteParaAlertas(s.Id, s.Tipo, s.Estado, s.FechaFactura, s.NitProveedor, s.DvProveedor,
                s.NombreVendedor != null && s.NombreVendedor.Trim() != "", s.DocumentoVendedor != null && s.DocumentoVendedor.Trim() != "",
                s.ValorLeido, s.NitComprador, s.ValorImpreso, s.NitImpreso, s.FechaImpresa, null, null, s.QrSinComparar,
                s.ValorConductor,
                // A17: no es un recibo informal (esos no se leen) y se agotaron los intentos sin lectura.
                s.Tipo != TipoSoporte.ReciboInformal && s.Estado != EstadoSoporte.Recibido
                    && s.FuenteLectura == FuenteLectura.Ninguna && s.IntentosLectura >= LecturaSoportes.LectorSoportes.MaximoIntentos
                    // O una de sus fotos agotó los intentos de abrirse (H31): aplica a cualquier tipo.
                    || s.Estado != EstadoSoporte.Recibido
                        && s.Archivos.Any(a => db.AperturasImagen.Any(x => x.Sha256 == a.Sha256 && x.Intentos >= AperturaImagen.MaximoIntentos)),
                // A05 (H15): lo que se leyó (o aceptó) para comparar con la foto parecida.
                s.ValorAceptado, s.NumeroFactura,
                // A18: lo cargó la oficina (canal, quién y cuándo).
                s.Origen == OrigenSoporte.CargadoPorOficina && s.CanalRecepcion != null && s.CargadoEn != null
                    ? new CargaDeOficina(s.CanalRecepcion.Value, db.Users.Where(u => u.Id == s.CargadoPorUsuarioId).Select(u => u.NombreCompleto).FirstOrDefault(),
                        s.CargadoEn.Value)
                    : null,
                s.FechaAproximada))
            .ToListAsync(ct))
            .Select(s => s with
            {
                Duplicados = duplicados.Where(d => d.Soporte == s.Id).Select(d => d.Coincidencia).ToList(),
                Similares = similares.Where(d => d.Soporte == s.Id)
                    .Select(d => new FotoParecida(d.Otro, d.OtroViaje, d.OtroValor, d.OtraFecha, d.OtroNumero, d.OtroSinLeer)).ToList(),
            })
            .ToList();
        var cedula = await db.Conductores.AsNoTracking().Where(c => c.Id == viaje.ConductorId).Select(c => c.Cedula).FirstOrDefaultAsync(ct);

        return new ContextoAlertas(viaje.Id, viaje.ModoLiquidacion, viaje.FechaInicio, viaje.FechaFin, FechaNegocio.Hoy(reloj),
            resultado, await SaldoAnteriorAsync(viaje.Id, viaje.ConductorId, viaje.Estado, ct), soportes,
            new ReglasAlertas(opciones.Value.UmbralRojo, DiasPlazoPago: opciones.Value.DiasPlazoPago), empresa.Value.Nit?.Trim(), cedula,
            await PartidaAsync(viaje.Id, viaje.ConductorId, viaje.Estado, ct));
    }

    /// <summary>A13: la partida del CierreViaje del viaje después de la compensación FIFO. Null si no está aprobado.</summary>
    private async Task<PartidaParaAlertas?> PartidaAsync(int viajeId, int conductorId, EstadoViaje estado, CancellationToken ct)
    {
        if (estado is not (EstadoViaje.Aprobado or EstadoViaje.Saldado)) return null;
        var movimientos = await db.MovimientosSaldo.AsNoTracking().Where(m => m.ConductorId == conductorId).ToListAsync(ct);
        var partida = CompensacionCuenta.Calcular(movimientos).LastOrDefault(p => p.ViajeId == viajeId);
        return partida is null ? null
            : new PartidaParaAlertas(partida.Pendiente,
                DateOnly.FromDateTime(new DateTimeOffset(DateTime.SpecifyKind(partida.CreadoEn, DateTimeKind.Utc)).ToOffset(FechaNegocio.DesfaseColombia).DateTime));
    }

    /// <summary>
    /// A04: para cada soporte del viaje, el primer soporte anterior (de cualquier viaje y conductor)
    /// con el mismo CUFE, el mismo NIT + número de factura o una foto con el mismo SHA-256.
    /// </summary>
    private async Task<List<(int Soporte, Coincidencia Coincidencia)>> DuplicadosAsync(int viajeId, CancellationToken ct)
    {
        var porCufe = await (
            from s in db.Soportes.AsNoTracking()
            where s.ViajeId == viajeId && s.Cufe != null
            from o in db.Soportes.AsNoTracking()
            where o.Cufe == s.Cufe && o.Id < s.Id && o.BorradoEn == null
            group o by s.Id into g
            select new { Soporte = g.Key, Otro = g.Min(o => o.Id) }).ToListAsync(ct);

        var porNumero = await (
            from s in db.Soportes.AsNoTracking()
            where s.ViajeId == viajeId && s.NitProveedor != null && s.NumeroFactura != null
            from o in db.Soportes.AsNoTracking()
            where o.NitProveedor == s.NitProveedor && o.NumeroFactura == s.NumeroFactura && o.Id < s.Id && o.BorradoEn == null
            group o by s.Id into g
            select new { Soporte = g.Key, Otro = g.Min(o => o.Id) }).ToListAsync(ct);

        var porFoto = await (
            from a in db.SoporteArchivos.AsNoTracking()
            where a.SoporteId != null && a.Soporte!.ViajeId == viajeId
            from b in db.SoporteArchivos.AsNoTracking()
            // Lo que la oficina borró antes de leerlo no cuenta como "foto anterior" (se cargó por error).
            where b.SoporteId != null && b.Sha256 == a.Sha256 && b.SoporteId < a.SoporteId && b.Soporte!.BorradoEn == null
            group b by a.SoporteId into g
            select new { Soporte = g.Key!.Value, Otro = g.Min(b => b.SoporteId)!.Value }).ToListAsync(ct);

        var otros = porCufe.Select(x => x.Otro).Concat(porNumero.Select(x => x.Otro)).Concat(porFoto.Select(x => x.Otro)).Distinct().ToList();
        var viajeDe = await db.Soportes.AsNoTracking().Where(s => otros.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.ViajeId, ct);

        return porCufe.Select(x => (x.Soporte, new Coincidencia("CUFE", x.Otro, viajeDe[x.Otro])))
            .Concat(porNumero.Select(x => (x.Soporte, new Coincidencia("NIT y número de factura", x.Otro, viajeDe[x.Otro]))))
            .Concat(porFoto.Select(x => (x.Soporte, new Coincidencia("foto", x.Otro, viajeDe[x.Otro]))))
            .ToList();
    }

    /// <summary>
    /// A05: fotos de los soportes del viaje casi idénticas (distancia de Hamming del dHash ≤ el umbral)
    /// a fotos de soportes anteriores. Nunca contra el mismo soporte; las idénticas (mismo SHA-256) son A04.
    /// </summary>
    private async Task<List<ParSimilar>> SimilaresAsync(int viajeId, CancellationToken ct)
    {
        var distancia = opciones.Value.DistanciaPHash;
        return await db.Database.SqlQuery<ParSimilar>($@"
            SELECT a.soporte_id AS ""Soporte"", b.soporte_id AS ""Otro"", o.viaje_id AS ""OtroViaje"",
                COALESCE(o.valor_aceptado, o.valor_leido) AS ""OtroValor"", o.fecha_factura AS ""OtraFecha"", o.numero_factura AS ""OtroNumero"",
                o.estado = 'Recibido' AS ""OtroSinLeer""
            FROM soporte_archivos a
            JOIN soportes s ON s.id = a.soporte_id
            JOIN soporte_archivos b ON b.soporte_id < a.soporte_id AND b.sha256 <> a.sha256 AND b.phash IS NOT NULL
                AND bit_count((a.phash # b.phash)::bit(64)) <= {distancia}
            JOIN soportes o ON o.id = b.soporte_id AND o.borrado_en IS NULL
            WHERE s.viaje_id = {viajeId} AND a.phash IS NOT NULL")
            .Distinct()
            .ToListAsync(ct);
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
