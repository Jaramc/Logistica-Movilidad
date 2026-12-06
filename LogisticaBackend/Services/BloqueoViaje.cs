using LogisticaBackend.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace LogisticaBackend.Services;

/// <summary>
/// Orden único de bloqueo (docs/bloqueos.md): primero el conductor (<c>FOR UPDATE</c>), después sus
/// viajes (<c>FOR UPDATE</c>, en orden de id) y después lo demás. Toda operación que cambia un viaje,
/// sus soportes, traslados, justificaciones, alertas o planilla, o la cuenta del conductor, toma aquí
/// sus bloqueos al empezar la transacción y revisa el estado después. Nadie escribe el
/// <c>FOR UPDATE</c> a mano: una prueba de arquitectura lo impide.
/// </summary>
/// <remarks>
/// Recuerda lo tomado en la transacción actual: pedir otra vez lo mismo no hace nada. Un conductor por
/// transacción. El conductor de un viaje no cambia nunca, así que se puede leer sin bloqueo antes de tomarlo.
/// </remarks>
public sealed class BloqueoViaje(AppDbContext db)
{
    private IDbContextTransaction? _transaccion;
    private int? _conductor;
    private readonly HashSet<int> _viajes = [];

    /// <summary>Toma el conductor. False si no existe.</summary>
    public async Task<bool> TomarConductorAsync(int conductorId, CancellationToken ct = default)
    {
        Sincronizar();
        if (_conductor == conductorId) return true;
        if (_conductor is not null)
        {
            throw new InvalidOperationException(
                $"La transacción ya tiene al conductor {_conductor}; no puede tomar también al {conductorId}.");
        }
        if (db.Database.IsRelational())
        {
            var existe = await db.Database
                .SqlQuery<int>($"SELECT id AS \"Value\" FROM conductores WHERE id = {conductorId} FOR UPDATE")
                .ToListAsync(ct);
            if (existe.Count == 0) return false;
        }
        _conductor = conductorId;
        return true;
    }

    /// <summary>
    /// Toma el conductor y después los viajes indicados que sean suyos, en orden de id. Devuelve los
    /// que quedaron tomados (un viaje que no existe o es de otro conductor no se toma). Null si el
    /// conductor no existe.
    /// </summary>
    public async Task<IReadOnlySet<int>?> TomarAsync(int conductorId, IEnumerable<int> viajeIds, CancellationToken ct = default)
    {
        if (!await TomarConductorAsync(conductorId, ct)) return null;
        var pendientes = viajeIds.Distinct().Where(id => !_viajes.Contains(id)).Order().ToArray();
        if (pendientes.Length > 0)
        {
            var tomados = db.Database.IsRelational()
                ? await db.Database.SqlQuery<int>(
                        $"SELECT id AS \"Value\" FROM viajes WHERE id = ANY({pendientes}) AND conductor_id = {conductorId} ORDER BY id FOR UPDATE")
                    .ToListAsync(ct)
                : await db.Viajes.Where(v => pendientes.Contains(v.Id) && v.ConductorId == conductorId).Select(v => v.Id).ToListAsync(ct);
            _viajes.UnionWith(tomados);
        }
        return _viajes;
    }

    /// <summary>Toma el conductor y el viaje. False si alguno no existe o el viaje no es de ese conductor.</summary>
    public async Task<bool> TomarAsync(int conductorId, int viajeId, CancellationToken ct = default) =>
        (await TomarAsync(conductorId, [viajeId], ct))?.Contains(viajeId) == true;

    /// <summary>
    /// Para quien solo conoce el viaje: lee su conductor (sin bloqueo; no cambia nunca) y toma los
    /// dos. Devuelve el conductor, o null si el viaje no existe.
    /// </summary>
    public async Task<int?> TomarViajeAsync(int viajeId, CancellationToken ct = default)
    {
        var conductorId = await db.Viajes.AsNoTracking().Where(v => v.Id == viajeId).Select(v => (int?)v.ConductorId).FirstOrDefaultAsync(ct);
        if (conductorId is not { } c) return null;
        return await TomarAsync(c, viajeId, ct) ? c : null;
    }

    /// <summary>¿La transacción actual ya tomó este viaje (y antes, su conductor)?</summary>
    public bool TieneViaje(int viajeId)
    {
        Sincronizar();
        return _viajes.Contains(viajeId);
    }

    /// <summary>¿La transacción actual ya tomó a este conductor?</summary>
    public bool TieneConductor(int conductorId)
    {
        Sincronizar();
        return _conductor == conductorId;
    }

    /// <summary>Falla si el viaje no se tomó con este ayudante en la transacción actual.</summary>
    public void ExigirViaje(int viajeId)
    {
        if (!TieneViaje(viajeId))
        {
            throw new InvalidOperationException(
                $"El viaje {viajeId} se iba a cambiar sin tomarlo con BloqueoViaje (primero el conductor, después el viaje).");
        }
    }

    /// <summary>Lo tomado vale solo para la transacción en la que se tomó.</summary>
    private void Sincronizar()
    {
        var actual = db.Database.CurrentTransaction;
        if (db.Database.IsRelational() && actual is null)
        {
            throw new InvalidOperationException("Los bloqueos del viaje se toman dentro de una transacción.");
        }
        if (ReferenceEquals(actual, _transaccion)) return;
        _transaccion = actual;
        _conductor = null;
        _viajes.Clear();
    }
}
