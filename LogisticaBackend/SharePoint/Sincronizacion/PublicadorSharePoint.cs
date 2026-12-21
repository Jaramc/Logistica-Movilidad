using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Domain.Services;
using LogisticaBackend.Services;
using Microsoft.EntityFrameworkCore;

namespace LogisticaBackend.SharePoint.Sincronizacion;

/// <param name="Conductores">Conductores con publicaciones pendientes en este ciclo.</param>
/// <param name="Publicados">Conductores cuyas publicaciones quedaron marcadas como hechas.</param>
/// <param name="Escrituras">Elementos escritos en SharePoint (sin contar las placas).</param>
public record ResultadoPublicacion(int Conductores, int Publicados, int PlacasCreadas, int Escrituras = 0);

/// <summary>
/// Publicación hacia SharePoint (bloque 7), después de la ingesta y la lectura:
/// - Sincroniza la lista Placas con los vehículos activos (crea las que faltan; nunca borra).
/// - Agrupa las publicaciones pendientes por conductor y calcula lo que debe ver en sus elementos:
///   viajes (salvo los saldados hace más de 30 días) con sus soportes, su perfil y sus reportes.
/// - Escribe solo si algo cambió y solo los campos que cambiaron, comparando con el hash de lo
///   último publicado (tabla publicaciones_elementos). Cada escritura crea una versión en
///   SharePoint (límite 100): las del conductor son la evidencia y no deben salir del historial.
/// Los elementos se eligen por la relación del conductor en Postgres, así que nunca se escriben
/// datos de un conductor en elementos de otro. PublicadoEn se marca solo si SharePoint respondió
/// bien; un fallo transitorio deja todo pendiente para el siguiente ciclo. Un 4xx se audita y no
/// frena el resto.
/// </summary>
public sealed class PublicadorSharePoint(
    AppDbContext db,
    ISitioViajes sitio,
    ICuentaConductorService cuenta,
    IConciliacionService conciliacion,
    IAuditoriaService auditoria,
    TimeProvider reloj,
    ILogger<PublicadorSharePoint> log)
{
    public const int MovimientosEnPerfil = 20;

    /// <summary>Soportes que cargó la oficina que se muestran en el perfil (los más recientes).</summary>
    public const int SoportesOficinaEnPerfil = 10;

    /// <summary>Días después de saldado en que un viaje (y sus soportes) se sigue publicando.</summary>
    public const int DiasSaldadoPublicable = 30;

    private sealed record Destino(ListaSitio Lista, int SpItemId, Dictionary<string, object?> Campos);

    public async Task<ResultadoPublicacion> PublicarAsync(CancellationToken cancellationToken = default)
    {
        var placasCreadas = await SincronizarPlacasAsync(cancellationToken);

        var pendientes = await db.PublicacionesPendientes.AsNoTracking()
            .Where(p => p.PublicadoEn == null)
            .Select(p => new { p.Id, p.ConductorId })
            .ToListAsync(cancellationToken);

        var publicados = 0;
        var escrituras = 0;
        foreach (var grupo in pendientes.GroupBy(p => p.ConductorId))
        {
            (bool Completo, int Escritos) resultado;
            try
            {
                resultado = await PublicarConductorAsync(grupo.Key, cancellationToken);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && cancellationToken.IsCancellationRequested))
            {
                log.LogWarning(ex, "No se pudo publicar al conductor {ConductorId}; se reintenta en el próximo ciclo.", grupo.Key);
                resultado = (false, 0);
            }
            finally
            {
                db.ChangeTracker.Clear();
            }
            escrituras += resultado.Escritos;

            if (!resultado.Completo) continue;
            var ids = grupo.Select(p => p.Id).ToList();
            var ahora = reloj.GetUtcNow().UtcDateTime;
            // Solo las que se leyeron al empezar: las que llegaron mientras tanto quedan para el siguiente ciclo.
            await db.PublicacionesPendientes.Where(p => ids.Contains(p.Id))
                .ExecuteUpdateAsync(u => u.SetProperty(p => p.PublicadoEn, ahora), cancellationToken);
            publicados++;
        }

        return new ResultadoPublicacion(pendientes.Select(p => p.ConductorId).Distinct().Count(), publicados, placasCreadas, escrituras);
    }

    /// <summary>Publica lo que cambió para el conductor. Completo = false si hubo un fallo transitorio.</summary>
    private async Task<(bool Completo, int Escritos)> PublicarConductorAsync(int conductorId, CancellationToken ct)
    {
        var ahora = reloj.GetUtcNow().UtcDateTime;
        var limiteSaldado = ahora.AddDays(-DiasSaldadoPublicable);

        // Viajes de la app, salvo los saldados hace más de 30 días; sus soportes van con ellos.
        var viajes = await db.Viajes.AsNoTracking().Include(v => v.Traslados)
            .Where(v => v.ConductorId == conductorId && v.SpItemId != null)
            .Where(v => v.Estado != EstadoViaje.Saldado
                || (v.SaldadoEn != null ? v.SaldadoEn >= limiteSaldado : v.AprobadoEn != null && v.AprobadoEn >= limiteSaldado))
            .ToListAsync(ct);
        var idsViajes = viajes.Select(v => v.Id).ToList();
        var soportes = await db.Soportes.AsNoTracking()
            // Los que cargó la oficina no tienen elemento en SharePoint (van en el resumen del perfil).
            .Where(s => s.Viaje!.ConductorId == conductorId && idsViajes.Contains(s.ViajeId) && s.SpItemId != null)
            .ToListAsync(ct);

        var destinos = new List<Destino>();
        foreach (var viaje in viajes)
        {
            destinos.Add(new Destino(ListaSitio.Viajes, viaje.SpItemId!.Value, new()
            {
                [CamposSp.IdSistema] = viaje.Id,
                [CamposSp.EstadoSistema] = viaje.Estado.ToString(),
                // Fase 3: la misma conciliación del cierre, contando también los soportes leídos sin revisar.
                [CamposSp.SaldoEstimado] = (await conciliacion.CalcularEstimadoAsync(viaje.Id, viaje.Flete, ct)).SaldoViajeCalculado,
                [CamposSp.TrasladosResumen] = string.Join("\n", viaje.Traslados.OrderBy(t => t.Fecha).ThenBy(t => t.Id).Select(TextosConductor.LineaTraslado)),
                [CamposSp.MensajeSistema] = TextosConductor.MensajeViaje(viaje),
            }));
        }
        foreach (var soporte in soportes)
        {
            destinos.Add(new Destino(ListaSitio.Soportes, soporte.SpItemId!.Value, new()
            {
                [CamposSp.IdSistema] = soporte.Id,
                [CamposSp.EstadoSistema] = soporte.Estado.ToString(),
                [CamposSp.ValorLeido] = soporte.ValorLeido,
                [CamposSp.ProveedorLeido] = TextosConductor.ProveedorLeido(soporte),
                [CamposSp.MotivoRechazo] = soporte.MotivoRechazo
                    ?? (soporte.EditadoTrasAprobacion ? TextosConductor.AvisoEdicionTrasAprobacion : null),
            }));
        }
        // Los de la app web no tienen elemento: el conductor ve la respuesta en la app.
        foreach (var reporte in await db.ReportesConductor.AsNoTracking().Where(r => r.ConductorId == conductorId && r.SpItemId != null).ToListAsync(ct))
        {
            destinos.Add(new Destino(ListaSitio.Reportes, reporte.SpItemId!.Value, new()
            {
                [CamposSp.EstadoSistema] = reporte.Estado.ToString(),
                [CamposSp.Respuesta] = reporte.Respuesta,
            }));
        }

        var perfil = await db.PerfilesSharePoint.AsNoTracking().FirstOrDefaultAsync(p => p.ConductorId == conductorId, ct);
        Destino? destinoPerfil = null;
        if (perfil is not null)
        {
            var saldo = await cuenta.ObtenerSaldoAsync(conductorId, ct);
            var movimientos = await db.MovimientosSaldo.AsNoTracking()
                .Where(m => m.ConductorId == conductorId)
                .OrderByDescending(m => m.Id).Take(MovimientosEnPerfil)
                .ToListAsync(ct);
            // Lo de la oficina no tiene elemento en SharePoint (y por la seguridad por elemento el conductor no lo
            // vería): va aquí, marcado "Cargado por la oficina". Primero los viajes que la oficina tiene abiertos,
            // luego los últimos soportes que cargó y después los movimientos de la cuenta.
            var viajesOficina = await db.Viajes.AsNoTracking()
                .Where(v => v.ConductorId == conductorId && v.CanalCreacion == CanalCreacionViaje.Panel
                    && (v.Estado == EstadoViaje.Abierto || v.Estado == EstadoViaje.EnRevision))
                .OrderBy(v => v.Id).Select(v => new { v.Vehiculo!.Placa, v.Origen, v.Destino, v.Estado }).ToListAsync(ct);
            var soportesOficina = await db.Soportes.AsNoTracking()
                .Where(s => s.Viaje!.ConductorId == conductorId && s.Origen == OrigenSoporte.CargadoPorOficina && s.BorradoEn == null)
                .OrderByDescending(s => s.Id).Take(SoportesOficinaEnPerfil).ToListAsync(ct);
            var viajesDeLaOficina = (await db.Viajes.AsNoTracking()
                .Where(v => v.ConductorId == conductorId && v.CanalCreacion == CanalCreacionViaje.Panel).Select(v => v.Id).ToListAsync(ct)).ToHashSet();
            var lineas = viajesOficina.Select(v => TextosConductor.LineaViajeOficina(v.Placa, v.Origen, v.Destino, v.Estado))
                .Concat(soportesOficina.Select(TextosConductor.LineaSoporteOficina))
                .Concat(movimientos.Select(m => TextosConductor.LineaMovimiento(m)
                    + (m.ViajeId is { } v && viajesDeLaOficina.Contains(v) ? TextosConductor.MarcaViajeOficina : "")));
            // ActualizadoEn no entra en la comparación: cambia siempre.
            destinoPerfil = new Destino(ListaSitio.Perfiles, perfil.SpItemId, new()
            {
                [CamposSp.IdSistema] = conductorId,
                [CamposSp.SaldoActual] = saldo,
                [CamposSp.SaldoTexto] = TextosConductor.SaldoTexto(saldo),
                [CamposSp.UltimosMovimientos] = string.Join("\n", lineas),
            });
        }

        var todos = new List<Destino>(destinos);
        if (destinoPerfil is not null) todos.Add(destinoPerfil);

        // Un elemento detenido (por una edición ajena o por un error, H24) conserva el aviso al dueño
        // hasta que se libere; al liberarlo cambia el valor (y su hash) y se publica el que corresponde.
        var detenidos = (await db.ElementosDetenidosSharePoint.AsNoTracking().Where(d => d.LiberadoEn == null)
            .Select(d => new { d.Lista, d.SpItemId, d.Motivo }).ToListAsync(ct)).ToDictionary(d => (d.Lista, d.SpItemId), d => d.Motivo);
        foreach (var d in todos)
        {
            if (!detenidos.TryGetValue((d.Lista.ToString(), d.SpItemId), out var motivo)) continue;
            d.Campos[SincronizadorSharePoint.CampoAviso(d.Lista)] = motivo == MotivoDetencion.ErrorPermanente
                ? SincronizadorSharePoint.MensajeErrorPermanente
                : SincronizadorSharePoint.MensajeDetenido;
        }

        // Lo último publicado de esos elementos.
        var claves = todos.Select(d => d.Lista.ToString() + ":" + d.SpItemId).ToHashSet();
        var listas = todos.Select(d => d.Lista.ToString()).Distinct().ToList();
        var ids = todos.Select(d => d.SpItemId).Distinct().ToList();
        var previos = (await db.PublicacionesElementos
                .Where(p => listas.Contains(p.Lista) && ids.Contains(p.SpItemId))
                .ToListAsync(ct))
            .Where(p => claves.Contains(p.Lista + ":" + p.SpItemId))
            .ToDictionary(p => (p.Lista, p.SpItemId));

        var transitorio = false;
        var escritos = 0;

        async Task<bool> PublicarAsync(Destino d, IReadOnlyDictionary<string, object?>? extra = null, bool forzar = false)
        {
            var hashes = d.Campos.ToDictionary(c => c.Key, c => HashValor(c.Value), StringComparer.Ordinal);
            previos.TryGetValue((d.Lista.ToString(), d.SpItemId), out var previo);
            var anteriores = previo is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : JsonSerializer.Deserialize<Dictionary<string, string>>(previo.Campos) ?? [];
            var cambiados = d.Campos.Where(c => !anteriores.TryGetValue(c.Key, out var h) || h != hashes[c.Key])
                .ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal);
            if (cambiados.Count == 0 && !forzar) return false;

            foreach (var (k, v) in extra ?? new Dictionary<string, object?>()) cambiados[k] = v;
            try
            {
                await sitio.ActualizarCamposAsync(d.Lista, d.SpItemId, cambiados, ct);
            }
            catch (SitioViajesException ex) when (SincronizadorSharePoint.EsTransitorio(ex))
            {
                transitorio = true;
                log.LogWarning("Publicación pendiente en {Lista} #{Id}: {Mensaje}", d.Lista, d.SpItemId, ex.Message);
                return false;
            }
            catch (SitioViajesException ex)
            {
                log.LogWarning("No se pudo publicar en {Lista} #{Id}: {Mensaje}", d.Lista, d.SpItemId, ex.Message);
                await auditoria.RegistrarAparteAsync(AccionesAuditoria.ErrorPublicacionSharePoint, false, null, d.Lista.ToString(), d.SpItemId.ToString(),
                    new { conductorId, mensaje = ex.Message, codigo = ex.CodigoHttp }, CancellationToken.None);
                return false;
            }

            // Solo después de que SharePoint respondió bien.
            var camposJson = JsonSerializer.Serialize(new SortedDictionary<string, string>(hashes, StringComparer.Ordinal));
            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(camposJson)));
            if (previo is null)
            {
                db.PublicacionesElementos.Add(new PublicacionElemento
                {
                    Lista = d.Lista.ToString(), SpItemId = d.SpItemId, Hash = hash, Campos = camposJson, ActualizadoEn = ahora,
                });
            }
            else
            {
                previo.Hash = hash;
                previo.Campos = camposJson;
                previo.ActualizadoEn = ahora;
            }
            await db.SaveChangesAsync(ct);
            escritos++;
            return true;
        }

        var algoEscrito = false;
        foreach (var destino in destinos)
        {
            algoEscrito |= await PublicarAsync(destino);
        }
        // El perfil va al final: se escribe si cambió lo suyo o si se escribió algo del conductor
        // (así ActualizadoEn dice cuándo se refrescó por última vez lo que ve).
        if (destinoPerfil is not null)
        {
            await PublicarAsync(destinoPerfil,
                new Dictionary<string, object?> { [CamposSp.ActualizadoEn] = MapeoSharePoint.AIso(ahora) },
                forzar: algoEscrito);
        }

        return (!transitorio, escritos);
    }

    /// <summary>SHA-256 del valor normalizado (18700, 18700.0 y 18700.00 dan lo mismo).</summary>
    public static string HashValor(object? valor)
    {
        var normalizado = MapeoSharePoint.Valor(valor) switch
        {
            decimal d => d / 1.0000000000000000000000000000m,
            var v => v,
        };
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(normalizado))));
    }

    /// <summary>Crea en Placas las placas de los vehículos activos que falten. Nunca borra.</summary>
    private async Task<int> SincronizarPlacasAsync(CancellationToken ct)
    {
        try
        {
            var activas = await db.Vehiculos.AsNoTracking().Where(v => v.Activo).Select(v => v.Placa).ToListAsync(ct);
            var existentes = await sitio.ListarPlacasAsync(ct);
            var creadas = 0;
            foreach (var placa in activas.Select(Placa.Normalizar).Distinct().Where(p => !existentes.ContainsKey(p)).Order(StringComparer.Ordinal))
            {
                await sitio.CrearPlacaAsync(placa, ct);
                creadas++;
            }
            return creadas;
        }
        catch (SitioViajesException ex)
        {
            log.LogWarning(ex, "No se pudo sincronizar la lista Placas; se reintenta en el próximo ciclo.");
            return 0;
        }
    }
}
