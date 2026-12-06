using System.Text.Json;
using FluentValidation;
using LogisticaBackend.Configuration;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.DTOs;
using LogisticaBackend.Interfaces;
using LogisticaBackend.Services;
using LogisticaBackend.Services.LecturaSoportes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LogisticaBackend.SharePoint.Sincronizacion;

/// <summary>Resumen de una lista en un ciclo.</summary>
/// <param name="DeltaAvanzado">true si se guardó el nuevo deltaLink (no hubo fallos transitorios).</param>
public record ResumenLista(ListaSitio Lista, int Procesados, int ConError, bool DeltaAvanzado, string? UltimoError);

/// <param name="Ejecutado">false si otro proceso tenía el advisory lock y este ciclo no hizo nada.</param>
/// <param name="SoportesLeidos">Soportes que el lector pasó a Leido en este ciclo.</param>
/// <param name="Publicacion">Resultado de la publicación hacia SharePoint (bloque 7).</param>
public record ResultadoSincronizacion(bool Ejecutado, IReadOnlyList<ResumenLista> Listas, int SoportesLeidos = 0, ResultadoPublicacion? Publicacion = null)
{
    public static readonly ResultadoSincronizacion Ocupado = new(false, []);
}

/// <summary>
/// Ingesta del sitio Viajes (bloque 5). Un advisory lock de Postgres evita dos ciclos a la vez.
/// Recorre Perfiles, Viajes, Soportes y Reportes con delta; cada elemento va en su propia
/// transacción y un elemento que falla se audita y no frena a los demás. Es idempotente por
/// SpItemId. Nunca borra nada en Postgres.
///
/// Las escrituras del backend también aparecen en el delta: la ingesta solo mira los campos que
/// escribe la app, escribe un aviso solo si cambia el valor que ya tiene el elemento, y en los
/// soportes reconoce sus propias escrituras por la huella de los campos de la app.
/// </summary>
public sealed partial class SincronizadorSharePoint
{
    /// <summary>Clave del advisory lock ("LM_SP").</summary>
    public const long ClaveBloqueo = 0x4C4D5F5350L;

    public const string MensajeSinVinculo = "Tu cuenta no está vinculada. Avisa a la administración.";

    public static readonly IReadOnlyList<ListaSitio> Orden = [ListaSitio.Perfiles, ListaSitio.Viajes, ListaSitio.Soportes, ListaSitio.Reportes];

    private readonly AppDbContext _db;
    private readonly ISitioViajes _sitio;
    private readonly IAlmacenArchivos _almacen;
    private readonly IPlanillaOcrService _ocr;
    private readonly ICuentaConductorService _cuenta;
    private readonly IAuditoriaService _auditoria;
    private readonly IValidator<AbrirViajeDto> _validadorViaje;
    private readonly LiquidacionesOptions _reglas;
    private readonly TimeProvider _reloj;
    private readonly ILogger<SincronizadorSharePoint> _log;
    private readonly LectorSoportes _lector;
    private readonly PublicadorSharePoint _publicador;
    private readonly IReevaluadorAlertas _alertas;
    private readonly BloqueoViaje _bloqueo;

    /// <summary>Soportes que se leen como máximo por ciclo (cada lectura puede ir a Azure).</summary>
    public const int LecturasPorCiclo = 50;

    private readonly AperturaImagenes _aperturas;
    private readonly ImagenesOptions _imagenes;

    // Cachés del ciclo (el sincronizador es scoped: uno por ciclo).
    private readonly Dictionary<Guid, Conductor?> _conductores = [];

    /// <summary>dHash de las fotos descargadas en el ciclo, por SHA-256 (fase 3, A05).</summary>
    private readonly Dictionary<string, long> _phashPorSha = [];
    private Dictionary<int, string>? _placasPorItem;

    /// <summary>Alguno de los adjuntos del elemento en curso se descartó por pasar del tope de megapixeles.</summary>
    private bool _hayImagenDemasiadoGrande;

    public SincronizadorSharePoint(AppDbContext db, ISitioViajes sitio, IAlmacenArchivos almacen, IPlanillaOcrService ocr,
        ICuentaConductorService cuenta, IAuditoriaService auditoria, IValidator<AbrirViajeDto> validadorViaje,
        IOptions<LiquidacionesOptions> reglas, TimeProvider reloj, ILogger<SincronizadorSharePoint> log, LectorSoportes lector,
        PublicadorSharePoint publicador, IReevaluadorAlertas alertas, AperturaImagenes aperturas, IOptions<ImagenesOptions> imagenes,
        BloqueoViaje bloqueo)
    {
        _bloqueo = bloqueo;
        _aperturas = aperturas;
        _imagenes = imagenes.Value;
        _alertas = alertas;
        _lector = lector;
        _publicador = publicador;
        _db = db;
        _sitio = sitio;
        _almacen = almacen;
        _ocr = ocr;
        _cuenta = cuenta;
        _auditoria = auditoria;
        _validadorViaje = validadorViaje;
        _reglas = reglas.Value;
        _reloj = reloj;
        _log = log;
    }

    public async Task<ResultadoSincronizacion> EjecutarCicloAsync(CancellationToken cancellationToken = default)
    {
        // El lock es de sesión: se toma y se suelta en la misma conexión, que queda abierta todo el ciclo.
        await _db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            var obtenido = await _db.Database
                .SqlQuery<bool>($"SELECT pg_try_advisory_lock({ClaveBloqueo}) AS \"Value\"")
                .SingleAsync(cancellationToken);
            if (!obtenido)
            {
                _log.LogInformation("Sincronización con SharePoint omitida: otro proceso tiene el bloqueo.");
                return ResultadoSincronizacion.Ocupado;
            }

            try
            {
                var resumen = new List<ResumenLista>();
                foreach (var lista in Orden)
                {
                    resumen.Add(await ProcesarListaAsync(lista, cancellationToken));
                }
                // Bloque 6: los soportes recién ingresados se leen en el mismo ciclo.
                var leidos = await _lector.LeerPendientesAsync(LecturasPorCiclo, cancellationToken);
                // Bloque 7: lo que cambió (ingesta, lectura y operaciones del panel) se publica al final.
                var publicacion = await _publicador.PublicarAsync(cancellationToken);
                return new ResultadoSincronizacion(true, resumen, leidos, publicacion);
            }
            finally
            {
                await _db.Database.ExecuteSqlAsync($"SELECT pg_advisory_unlock({ClaveBloqueo})", CancellationToken.None);
            }
        }
        finally
        {
            await _db.Database.CloseConnectionAsync();
        }
    }

    private async Task<ResumenLista> ProcesarListaAsync(ListaSitio lista, CancellationToken ct)
    {
        var clave = lista.ToString();
        var deltaGuardado = await _db.SyncEstados.AsNoTracking().Where(s => s.Lista == clave).Select(s => s.DeltaLink).FirstOrDefaultAsync(ct);

        var procesados = 0;
        var conError = 0;
        var transitorio = false;
        string? ultimoError = null;
        string? nuevoDelta = null;
        var enlace = deltaGuardado;

        // Primero lo que un Administrador liberó: no vuelve en el delta si nadie lo modifica.
        foreach (var error in await ProcesarLiberadosAsync(lista, ct))
        {
            conError++;
            ultimoError = error;
        }

        try
        {
            while (true)
            {
                var pagina = await _sitio.LeerCambiosAsync(lista, enlace, ct);
                foreach (var elemento in pagina.Elementos)
                {
                    var error = await ProcesarEnTransaccionAsync(lista, elemento, ct);
                    if (error is null)
                    {
                        procesados++;
                        continue;
                    }
                    conError++;
                    ultimoError = error.Value.Mensaje;
                    transitorio |= error.Value.Transitorio;
                }

                if (pagina.DeltaLink is not null)
                {
                    nuevoDelta = pagina.DeltaLink;
                    break;
                }
                enlace = pagina.SiguientePagina ?? throw new SitioViajesException($"La página de cambios de {lista} no trae enlace siguiente ni deltaLink.");
            }
        }
        catch (SitioViajesException ex)
        {
            // Falla al leer una página (p. ej. 429 tras agotar los reintentos): el siguiente ciclo
            // vuelve a empezar desde el último deltaLink guardado; lo ya procesado es idempotente.
            transitorio = true;
            ultimoError = $"No se pudieron leer los cambios de {lista}: {ex.Message}";
            _log.LogWarning(ex, "Sincronización de {Lista} interrumpida.", lista);
        }

        // Un fallo transitorio deja el deltaLink anterior para reintentar en el próximo ciclo.
        var avanzar = !transitorio && nuevoDelta is not null;
        var estado = await _db.SyncEstados.FirstOrDefaultAsync(s => s.Lista == clave, ct);
        if (estado is null)
        {
            estado = new SyncEstado { Lista = clave };
            _db.SyncEstados.Add(estado);
        }
        if (avanzar) estado.DeltaLink = nuevoDelta;
        estado.UltimaEjecucion = _reloj.GetUtcNow().UtcDateTime;
        estado.UltimoError = ultimoError is null ? null : PlanillaDesdeApp.Recortar(ultimoError, 2000);
        await _db.SaveChangesAsync(ct);
        _db.ChangeTracker.Clear();

        return new ResumenLista(lista, procesados, conError, avanzar, estado.UltimoError);
    }

    /// <summary>
    /// Procesa un elemento en su propia transacción. Devuelve null si salió bien.
    /// Orden único (docs/bloqueos.md): primero lo externo, sin transacción ni bloqueos (historial,
    /// adjuntos descargados al almacén y OCR de la planilla). Después se toman el conductor y el viaje
    /// del elemento y se comprueba que el elemento no haya cambiado desde que se leyó; si cambió, lo
    /// hecho se descarta (los archivos se quedan en el almacén) y se reintenta en el siguiente ciclo.
    /// Todo lo que revisa estado (viaje aprobado, viaje abierto…) corre después de tomar los bloqueos.
    /// </summary>
    /// <param name="liberadoId">Fila de elementos_detenidos que se procesa tras liberarla; se marca en la misma transacción.</param>
    private async Task<(string Mensaje, bool Transitorio)?> ProcesarEnTransaccionAsync(ListaSitio lista, ElementoSp elemento, CancellationToken ct, long? liberadoId = null)
    {
        _hayImagenDemasiadoGrande = false;
        _versionesEnCurso = null; // el historial se vuelve a pedir para cada elemento y cada ciclo
        _adjuntosEnCurso = null;
        _guardadosEnCurso.Clear();
        _ocrEnCurso.Clear();
        _avisadosEnCurso.Clear();
        try
        {
            var objetivo = await ObjetivoAsync(lista, elemento, ct);
            if (objetivo is not null) await PrecargarAsync(lista, elemento, objetivo, ct);

            await using var transaccion = await _db.Database.BeginTransactionAsync(ct);
            if (objetivo is { } o)
            {
                if (o.ViajeId is { } v) await _bloqueo.TomarAsync(o.ConductorId, v, ct);
                else await _bloqueo.TomarConductorAsync(o.ConductorId, ct);
                await ExigirSinCambiosAsync(lista, elemento, ct);
            }

            // H24: un elemento detenido por un error que vuelve en el delta se procesa otra vez; si entra
            // (el dueño lo corrigió), la detención se cierra sola y se quita el aviso.
            var detenidoPorError = liberadoId is null ? await DetenidoPorErrorAsync(lista, elemento.Id, ct) : null;
            await ProcesarElementoAsync(lista, elemento, transaccion, ct, liberadoId is not null);
            if (liberadoId is { } id) (await _db.ElementosDetenidosSharePoint.SingleAsync(d => d.Id == id, ct)).ProcesadoEn = Ahora;
            if (detenidoPorError is { Motivo: MotivoDetencion.ErrorPermanente }) // si no, una edición ajena lo volvió a detener
                await CerrarDetencionPorErrorAsync(lista, elemento, detenidoPorError, ct);
            // Entró: se olvidan sus fallos transitorios (el tope cuenta ciclos seguidos).
            var claveLista = lista.ToString();
            await _db.FallosTransitoriosSharePoint.Where(f => f.Lista == claveLista && f.SpItemId == elemento.Id).ExecuteDeleteAsync(ct);
            await _db.SaveChangesAsync(ct);
            // Fase 3: las alertas del viaje afectado (y su auditoría) en la misma transacción. Si el
            // viaje se creó en esta transacción, se toma ahora (su conductor ya está tomado).
            if (await ViajeDelElementoAsync(lista, elemento.Id, ct) is { } viajeId && await _bloqueo.TomarViajeAsync(viajeId, ct) is not null)
                await _alertas.ReevaluarAsync(viajeId, ct);
            await transaccion.CommitAsync(ct);
            return null;
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            // La transacción ya se revirtió al salir del bloque.
            var cambio = ex is ElementoCambiadoException;
            // H38: un interbloqueo, un conflicto de versión o un bloqueo que se agotó se reintentan en el siguiente ciclo.
            var transitorio = cambio || ex is SitioViajesException s && EsTransitorio(s) || EsTransitorioBaseDatos(ex);
            var detalle = MensajeDeError(ex);
            var mensaje = $"{lista} #{elemento.Id}: {detalle}";
            _log.LogWarning(ex, "Error al sincronizar el elemento {Id} de {Lista}.", elemento.Id, lista);
            if (!cambio)
            {
                await _auditoria.RegistrarAparteAsync(AccionesAuditoria.ErrorSincronizacionSharePoint, false, null, lista.ToString(), elemento.Id.ToString(),
                    new { mensaje = detalle, tipo = ex.GetType().Name, transitorio }, CancellationToken.None);
            }
            // H24: un error permanente no se pierde en silencio: el elemento queda detenido, con aviso al
            // dueño. Si no se puede dejar constancia, se trata como transitorio (el delta no avanza).
            if (!transitorio && !await DetenerPorErrorAsync(lista, elemento, detalle)) transitorio = true;
            // Tope (H38): un elemento que falla de forma transitoria en MaxFallosTransitorios ciclos seguidos se
            // detiene como un error permanente, con el último error.
            else if (transitorio && await ContarFalloTransitorioAsync(lista, elemento.Id, detalle) is var seguidos && seguidos >= MaxFallosTransitorios
                && await DetenerPorErrorAsync(lista, elemento, $"{detalle} ({seguidos} ciclos seguidos con errores transitorios)"))
            {
                transitorio = false;
                mensaje = $"{lista} #{elemento.Id}: detenido tras {seguidos} ciclos seguidos con errores transitorios. Último: {detalle}";
            }
            return (mensaje, transitorio);
        }
        finally
        {
            _db.ChangeTracker.Clear();
        }
    }

    /// <summary>Conductor y viaje que el elemento puede cambiar (el viaje es null para un viaje nuevo).</summary>
    private sealed record Objetivo(int ConductorId, int? ViajeId, string CodigoConductor);

    /// <summary>
    /// A quién toca el elemento, leído sin bloqueos (el conductor de un viaje y el viaje de un soporte
    /// no cambian). Null para las listas que no cambian viajes ni la cuenta (Perfiles, Reportes).
    /// </summary>
    private async Task<Objetivo?> ObjetivoAsync(ListaSitio lista, ElementoSp e, CancellationToken ct)
    {
        if (e.Eliminado) return null;
        switch (lista)
        {
            case ListaSitio.Viajes:
            {
                var viaje = await _db.Viajes.AsNoTracking().Where(v => v.SpItemId == e.Id)
                    .Select(v => new { v.Id, v.ConductorId, v.Conductor!.Codigo }).FirstOrDefaultAsync(ct);
                if (viaje is not null) return new Objetivo(viaje.ConductorId, viaje.Id, viaje.Codigo);
                return await ConductorAsync(e.CreadoPor, ct) is { } c ? new Objetivo(c.Id, null, c.Codigo) : null;
            }
            case ListaSitio.Soportes:
            {
                var soporte = await _db.Soportes.AsNoTracking().Where(s => s.SpItemId == e.Id)
                    .Select(s => new { s.ViajeId, s.Viaje!.ConductorId, s.Viaje.Conductor!.Codigo }).FirstOrDefaultAsync(ct);
                if (soporte is not null) return new Objetivo(soporte.ConductorId, soporte.ViajeId, soporte.Codigo);
                if (MapeoSharePoint.ASoporte(e).ViajeId is not { } viajeSp) return null;
                var viaje = await _db.Viajes.AsNoTracking().Where(v => v.SpItemId == viajeSp)
                    .Select(v => new { v.Id, v.ConductorId }).FirstOrDefaultAsync(ct);
                // Los archivos se guardan con el código de quien envía (como en la ingesta).
                var creador = await ConductorAsync(e.CreadoPor, ct);
                return viaje is null ? null : new Objetivo(viaje.ConductorId, viaje.Id, creador?.Codigo ?? "");
            }
            default:
                return null;
        }
    }

    /// <summary>
    /// Lo externo antes de los bloqueos: el historial de versiones, la lista de adjuntos y los adjuntos
    /// (al almacén, por SHA-256; nunca se sobrescriben) y el OCR de la planilla. Lo que el
    /// procesamiento pida después sale de aquí; lo que no se previó se pide en ese momento.
    /// </summary>
    private async Task PrecargarAsync(ListaSitio lista, ElementoSp e, Objetivo o, CancellationToken ct)
    {
        if (ListasConDueno.Contains(lista) && e.CreadoPor is not null) await VersionesAsync(lista, e.Id, ct);
        if (o.ViajeId is not { } viajeId) return; // viaje nuevo: sus archivos van a una carpeta que aún no existe

        bool descargar;
        if (lista == ListaSitio.Soportes)
        {
            var recibido = await _db.Soportes.AsNoTracking().Where(x => x.SpItemId == e.Id)
                .Select(x => new { x.HuellaApp, x.UltimaModificacionVista }).FirstOrDefaultAsync(ct);
            // Uno ya recibido solo se descarga si hay algo que comparar con el snapshot (no en los ecos del backend).
            descargar = recibido is null
                ? MapeoSharePoint.ASoporte(e).Listo
                : await EdicionPorRevisarAsync(recibido.HuellaApp, recibido.UltimaModificacionVista, e, await AdjuntosAsync(lista, e.Id, ct), ct);
        }
        else
        {
            // Solo el envío a revisión de un viaje que sigue abierto descarga la planilla.
            descargar = lista == ListaSitio.Viajes && MapeoSharePoint.AViaje(e).EstadoApp == CamposSp.EstadoAppEnviadoARevision
                && await _db.Viajes.AnyAsync(v => v.Id == viajeId && v.Estado == EstadoViaje.Abierto, ct);
        }
        if (!descargar) return;

        var adjuntos = await AdjuntosAsync(lista, e.Id, ct);
        if (TieneNombresRepetidos(adjuntos)) return;
        (string Nombre, ArchivoAlmacenado Archivo)? primero = null;
        foreach (var adjunto in adjuntos)
        {
            var guardado = await GuardarAdjuntoAsync(lista, e.Id, adjunto.Nombre, o.CodigoConductor, viajeId, ct);
            primero ??= guardado;
        }
        if (lista != ListaSitio.Viajes || primero is not { } foto || await _db.Planillas.AnyAsync(p => p.ViajeId == viajeId, ct)) return;
        try
        {
            await OcrPlanillaAsync(foto.Archivo.RutaRelativa, ct);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            // Se vuelve a intentar al procesar; si falla otra vez, el viaje pasa a revisión sin planilla.
            _log.LogWarning(ex, "El OCR de la planilla del viaje {ViajeId} falló al precargar.", viajeId);
        }
    }

    /// <summary>
    /// Con el conductor y el viaje ya tomados: si antes se pidieron sus adjuntos y el elemento cambió
    /// desde que se leyó del delta, lo hecho se descarta y se reintenta en el siguiente ciclo.
    /// </summary>
    private async Task ExigirSinCambiosAsync(ListaSitio lista, ElementoSp e, CancellationToken ct)
    {
        if (_adjuntosEnCurso is null) return; // no se pidió nada del elemento: lo que siga se lee ya con los bloqueos
        var actual = await _sitio.LeerElementoAsync(lista, e.Id, ct);
        if (actual is null || actual.Eliminado || actual.ModificadoEn != e.ModificadoEn)
        {
            throw new ElementoCambiadoException($"El elemento cambió mientras se sincronizaba; se reintenta en el siguiente ciclo.");
        }
    }

    /// <summary>Campos del backend que se escribieron (o ya tenían ese valor) en el elemento en curso.</summary>
    private readonly HashSet<string> _avisadosEnCurso = [];

    // Lo precargado del elemento en curso (se vacía con cada elemento).
    private (ListaSitio Lista, int Id, IReadOnlyList<AdjuntoSp> Adjuntos)? _adjuntosEnCurso;
    private readonly Dictionary<(ListaSitio, int, string, string, int), (string Nombre, ArchivoAlmacenado Archivo)?> _guardadosEnCurso = [];
    private readonly Dictionary<string, PlanillaOcrResponseDto> _ocrEnCurso = [];

    private async Task<IReadOnlyList<AdjuntoSp>> AdjuntosAsync(ListaSitio lista, int id, CancellationToken ct)
    {
        if (_adjuntosEnCurso is { } a && a.Lista == lista && a.Id == id) return a.Adjuntos;
        var adjuntos = await _sitio.ListarAdjuntosAsync(lista, id, ct);
        _adjuntosEnCurso = (lista, id, adjuntos);
        return adjuntos;
    }

    private async Task<PlanillaOcrResponseDto> OcrPlanillaAsync(string rutaFoto, CancellationToken ct)
    {
        if (_ocrEnCurso.TryGetValue(rutaFoto, out var lectura)) return lectura;
        await using (var foto = _almacen.Abrir(rutaFoto))
        {
            lectura = await _ocr.ProcesarPlanillaAsync(foto, ct);
        }
        _ocrEnCurso[rutaFoto] = lectura;
        return lectura;
    }

    /// <summary>
    /// Procesa el estado actual de los elementos liberados. Un fallo transitorio deja el elemento
    /// pendiente para el próximo ciclo; uno permanente se audita y no se repite (como en el delta).
    /// </summary>
    private async Task<List<string>> ProcesarLiberadosAsync(ListaSitio lista, CancellationToken ct)
    {
        var errores = new List<string>();
        var liberados = await _db.ElementosDetenidosSharePoint.AsNoTracking()
            .Where(d => d.Lista == lista.ToString() && d.LiberadoEn != null && d.ProcesadoEn == null)
            .OrderBy(d => d.Id).Select(d => new { d.Id, d.SpItemId }).ToListAsync(ct);
        foreach (var liberado in liberados)
        {
            (string Mensaje, bool Transitorio)? error = null;
            try
            {
                if (await _sitio.LeerElementoAsync(lista, liberado.SpItemId, ct) is { } elemento)
                {
                    error = await ProcesarEnTransaccionAsync(lista, elemento, ct, liberado.Id);
                    if (error is null) continue;
                }
            }
            catch (SitioViajesException ex)
            {
                error = ($"{lista} #{liberado.SpItemId}: {ex.Message}", EsTransitorio(ex));
            }

            if (error is { } e)
            {
                errores.Add(e.Mensaje);
                if (e.Transitorio) continue;
            }
            // Ya no existe, o falló de forma permanente: no se reintenta en cada ciclo.
            var ahora = Ahora;
            await _db.ElementosDetenidosSharePoint.Where(d => d.Id == liberado.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(d => d.ProcesadoEn, ahora), ct);
        }
        return errores;
    }

    /// <summary>Viaje al que pertenece el elemento (el propio viaje o el del soporte), si ya está registrado.</summary>
    private Task<int?> ViajeDelElementoAsync(ListaSitio lista, int spItemId, CancellationToken ct) => lista switch
    {
        ListaSitio.Viajes => _db.Viajes.Where(v => v.SpItemId == spItemId).Select(v => (int?)v.Id).FirstOrDefaultAsync(ct),
        ListaSitio.Soportes => _db.Soportes.Where(s => s.SpItemId == spItemId).Select(s => (int?)s.ViajeId).FirstOrDefaultAsync(ct),
        _ => Task.FromResult<int?>(null),
    };

    /// <summary>429, 503, 5xx, 408 y errores de red se reintentan en el próximo ciclo; un 4xx no.</summary>
    public static bool EsTransitorio(SitioViajesException ex) =>
        ex.EsLimite || ex.CodigoHttp is null or 408 or >= 500;

    /// <summary>
    /// H38: errores de la base que se arreglan reintentando: interbloqueo (40P01), serialización (40001),
    /// bloqueo no disponible o agotado (55P03), consulta cancelada por tiempo (57014), un conflicto de
    /// versión (xmin) y los que Npgsql marca como transitorios (conexión, base reiniciándose…).
    /// </summary>
    public static bool EsTransitorioBaseDatos(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            switch (e)
            {
                case DbUpdateConcurrencyException:
                    return true;
                case Npgsql.PostgresException pg:
                    return pg.IsTransient || pg.SqlState is Npgsql.PostgresErrorCodes.DeadlockDetected or Npgsql.PostgresErrorCodes.SerializationFailure
                        or Npgsql.PostgresErrorCodes.LockNotAvailable or Npgsql.PostgresErrorCodes.QueryCanceled;
                case Npgsql.NpgsqlException { IsTransient: true }:
                case TimeoutException:
                    return true;
            }
        }
        return false;
    }

    /// <summary>
    /// El mensaje que sirve: EF envuelve los errores de Postgres ("likely due to a transient failure",
    /// "An error occurred while saving"); aquí va el de Postgres, con su código.
    /// </summary>
    public static string MensajeDeError(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is Npgsql.PostgresException pg) return $"{pg.SqlState}: {pg.MessageText}";
        }
        return ex.Message;
    }

    /// <summary>Ciclos seguidos con un error transitorio tras los que un elemento se detiene (H38).</summary>
    public const int MaxFallosTransitorios = 10;

    /// <summary>
    /// Suma un fallo transitorio seguido del elemento y devuelve cuántos lleva, o 0 si no se pudo
    /// guardar (la base no responde: se sigue reintentando).
    /// </summary>
    private async Task<int> ContarFalloTransitorioAsync(ListaSitio lista, int spItemId, string error)
    {
        var clave = lista.ToString();
        var texto = PlanillaDesdeApp.Recortar(MapeoSharePoint.QuitarControles(error), 2000) ?? "";
        var ahora = Ahora;
        try
        {
            // INSERT … RETURNING no se puede componer: se lee la lista tal cual.
            var filas = await _db.Database.SqlQuery<int>($"""
                INSERT INTO fallos_transitorios_sharepoint (lista, sp_item_id, consecutivos, ultimo_error, actualizado_en)
                VALUES ({clave}, {spItemId}, 1, {texto}, {ahora})
                ON CONFLICT (lista, sp_item_id) DO UPDATE
                SET consecutivos = fallos_transitorios_sharepoint.consecutivos + 1,
                    ultimo_error = EXCLUDED.ultimo_error, actualizado_en = EXCLUDED.actualizado_en
                RETURNING consecutivos AS "Value"
                """).ToListAsync(CancellationToken.None);
            return filas.Single();
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "No se pudo contar el fallo transitorio de {Lista} #{Id}.", lista, spItemId);
            return 0;
        }
    }

    public const string MensajeErrorPermanente =
        "No pudimos registrar esto por un error del sistema. La administración ya fue avisada; si hace falta, te contactará.";

    public const string ComentarioErrorCorregido = "Se corrigió en SharePoint y entró al sincronizar de nuevo.";

    /// <summary>
    /// H24: el elemento que había fallado entró. La detención se cierra y se quita el aviso, salvo que el
    /// procesamiento haya escrito ese campo (p. ej., el motivo de un rechazo). Lo publicado se olvida para
    /// que la publicación reescriba todos los campos del backend con su valor correcto.
    /// </summary>
    private async Task CerrarDetencionPorErrorAsync(ListaSitio lista, ElementoSp e, ElementoDetenidoSharePoint detenido, CancellationToken ct)
    {
        detenido.LiberadoEn = detenido.ProcesadoEn = Ahora;
        detenido.ComentarioLiberacion = ComentarioErrorCorregido;
        var campo = CampoAviso(lista);
        if (!_avisadosEnCurso.Contains(campo)) await AvisarAsync(lista, e, new Dictionary<string, object?> { [campo] = null }, ct);
        var clave = lista.ToString();
        await _db.PublicacionesElementos.Where(p => p.Lista == clave && p.SpItemId == e.Id).ExecuteDeleteAsync(ct);
        if (await ConductorIdAsync(e.CreadoPor, ct) is { } dueno) Encolar(dueno, "ElementoLiberado");
    }

    private Task<ElementoDetenidoSharePoint?> DetenidoPorErrorAsync(ListaSitio lista, int spItemId, CancellationToken ct)
    {
        var clave = lista.ToString();
        return _db.ElementosDetenidosSharePoint.FirstOrDefaultAsync(d =>
            d.Lista == clave && d.SpItemId == spItemId && d.LiberadoEn == null && d.Motivo == MotivoDetencion.ErrorPermanente, ct);
    }

    /// <summary>
    /// H24: deja el elemento en "Elementos detenidos" con el error y le avisa al dueño en el propio
    /// elemento. Si ya estaba detenido por un error, solo actualiza el mensaje. Devuelve false si no
    /// se pudo guardar (la base no responde): entonces el elemento se reintenta como transitorio.
    /// </summary>
    private async Task<bool> DetenerPorErrorAsync(ListaSitio lista, ElementoSp e, string error)
    {
        var ct = CancellationToken.None;
        var clave = lista.ToString();
        // Un NUL (o cualquier carácter de control) del valor que falló no puede ir a Postgres.
        var texto = PlanillaDesdeApp.Recortar(MapeoSharePoint.QuitarControles(error), 2000);
        try
        {
            _db.ChangeTracker.Clear();
            var detenido = await _db.ElementosDetenidosSharePoint.FirstOrDefaultAsync(d => d.Lista == clave && d.SpItemId == e.Id && d.LiberadoEn == null, ct);
            if (detenido is null)
            {
                detenido = new ElementoDetenidoSharePoint
                {
                    Lista = clave, SpItemId = e.Id, CreadoPor = e.CreadoPor ?? Guid.Empty, DetenidoEn = Ahora, Motivo = MotivoDetencion.ErrorPermanente,
                };
                _db.ElementosDetenidosSharePoint.Add(detenido);
                if (await ConductorIdAsync(e.CreadoPor, ct) is { } dueno) Encolar(dueno, "ElementoDetenido");
            }
            // Detenido por una edición ajena: sigue así (lo que falló es el cambio que nadie revisó todavía).
            if (detenido.Motivo == MotivoDetencion.ErrorPermanente) detenido.Error = texto;
            await _db.SaveChangesAsync(ct);
            // Al liberarlo, los fallos transitorios se vuelven a contar desde cero.
            await _db.FallosTransitoriosSharePoint.Where(f => f.Lista == clave && f.SpItemId == e.Id).ExecuteDeleteAsync(ct);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "No se pudo detener {Lista} #{Id} tras un error permanente; se reintenta en el siguiente ciclo.", lista, e.Id);
            return false;
        }
        finally
        {
            _db.ChangeTracker.Clear();
        }

        try
        {
            await AvisarAsync(lista, e, new Dictionary<string, object?> { [CampoAviso(lista)] = MensajeErrorPermanente }, ct);
        }
        catch (SitioViajesException ex)
        {
            // El elemento queda detenido aunque no se le pueda avisar al dueño; la publicación vuelve a intentarlo si es suyo.
            _log.LogWarning(ex, "No se pudo avisar al dueño de {Lista} #{Id}.", lista, e.Id);
            await _auditoria.RegistrarAparteAsync(AccionesAuditoria.ErrorPublicacionSharePoint, false, null, clave, e.Id.ToString(),
                new { mensaje = ex.Message, codigo = ex.CodigoHttp }, ct);
        }
        return true;
    }

    private async Task ProcesarElementoAsync(ListaSitio lista, ElementoSp e, Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx, CancellationToken ct, bool liberado = false)
    {
        if (e.Eliminado)
        {
            // El conductor no tiene permiso de eliminar: si pasa, es una alerta. Nada se borra en Postgres.
            // Fase 3, bloque 7: se guarda con el SaveChanges de la transacción del elemento.
            _auditoria.Registrar(AccionesAuditoria.ElementoSharePointEliminado, false, null, lista.ToString(), e.Id.ToString(),
                new { lista = lista.ToString(), spItemId = e.Id });
            return;
        }

        // Ediciones ajenas: si alguna versión de usuario desde la última procesada no la hizo el
        // creador, el cambio no se procesa (ni siquiera lo que el creador haya editado encima).
        var control = await RevisarVersionesAsync(lista, e, ct);
        if (control is { Ajenas: true }) return;

        if (liberado)
        {
            // Se quita el aviso y se olvida lo último publicado: la publicación de este ciclo reescribe
            // todos los campos del backend con su valor correcto.
            await AvisarAsync(lista, e, new Dictionary<string, object?> { [CampoAviso(lista)] = null }, ct);
            var clave = lista.ToString();
            await _db.PublicacionesElementos.Where(p => p.Lista == clave && p.SpItemId == e.Id).ExecuteDeleteAsync(ct);
            if (await ConductorIdAsync(e.CreadoPor, ct) is { } dueno) Encolar(dueno, "ElementoLiberado");
        }

        await (lista switch
        {
            ListaSitio.Perfiles => ProcesarPerfilAsync(e, ct),
            ListaSitio.Viajes => ProcesarViajeAsync(e, tx, ct),
            ListaSitio.Soportes => ProcesarSoporteAsync(e, ct),
            ListaSitio.Reportes => ProcesarReporteAsync(e, ct),
            _ => Task.CompletedTask,
        });

        if (control is { UltimaVersion: { } ultima })
        {
            var marca = await _db.VersionesSharePointProcesadas.FirstOrDefaultAsync(v => v.Lista == lista.ToString() && v.SpItemId == e.Id, ct);
            if (marca is null)
            {
                _db.VersionesSharePointProcesadas.Add(new VersionSharePointProcesada { Lista = lista.ToString(), SpItemId = e.Id, UltimaVersion = ultima, ActualizadoEn = Ahora });
            }
            else if (ultima > marca.UltimaVersion)
            {
                marca.UltimaVersion = ultima;
                marca.ActualizadoEn = Ahora;
            }
        }
    }

    /// <summary>Listas que escriben los conductores: cada elemento tiene un dueño (createdBy).</summary>
    private static readonly HashSet<ListaSitio> ListasConDueno = [ListaSitio.Viajes, ListaSitio.Soportes, ListaSitio.Reportes, ListaSitio.Perfiles];

    private sealed record ControlVersiones(bool Ajenas, decimal? UltimaVersion);

    /// <summary>
    /// Revisa el historial de versiones desde la última procesada. Las versiones de la aplicación
    /// (ModificadoPor null, como las escrituras del backend) no cuentan. Cada versión de otro usuario
    /// se audita una sola vez como EdicionAjenaSharePoint; en un soporte, también como SoporteSospechoso.
    /// Devuelve null si la lista no tiene dueño o el elemento no tiene creador conocido.
    /// </summary>
    private async Task<ControlVersiones?> RevisarVersionesAsync(ListaSitio lista, ElementoSp e, CancellationToken ct)
    {
        if (!ListasConDueno.Contains(lista) || e.CreadoPor is not { } creador) return null;

        var claveLista = lista.ToString();
        var procesada = await _db.VersionesSharePointProcesadas.AsNoTracking()
            .Where(v => v.Lista == claveLista && v.SpItemId == e.Id)
            .Select(v => (decimal?)v.UltimaVersion)
            .FirstOrDefaultAsync(ct) ?? 0m;
        // Lo que un Administrador ya revisó al liberar el elemento tampoco se vuelve a mirar.
        var revisada = await _db.ElementosDetenidosSharePoint
            .Where(d => d.Lista == claveLista && d.SpItemId == e.Id && d.LiberadoEn != null)
            .MaxAsync(d => (decimal?)d.UltimaVersionAjena, ct) ?? 0m;
        var desde = Math.Max(procesada, revisada);
        var nuevas = (await VersionesAsync(lista, e.Id, ct))
            .Select(v => (Version: v, Numero: NumeroVersion(v.Id)))
            .Where(v => v.Numero > desde)
            .OrderBy(v => v.Numero)
            .ToList();
        var ajenas = nuevas.Where(v => v.Version.ModificadoPor is { } autor && autor != creador).ToList();
        if (ajenas.Count == 0)
        {
            return new ControlVersiones(false, nuevas.Count > 0 ? nuevas[^1].Numero : null);
        }

        var conductorCreador = await ConductorIdAsync(creador, ct);
        foreach (var (version, _) in ajenas)
        {
            var clave = new { lista = lista.ToString(), spItemId = e.Id, version = version.Id };
            var yaAuditada = await _db.Auditoria.AsNoTracking().AnyAsync(a =>
                a.Accion == AccionesAuditoria.EdicionAjenaSharePoint && EF.Functions.JsonContains(a.Detalle!, JsonSerializer.Serialize(clave)), ct);
            if (yaAuditada) continue;

            var conductorEditor = await ConductorIdAsync(version.ModificadoPor, ct);
            await _auditoria.RegistrarAparteAsync(AccionesAuditoria.EdicionAjenaSharePoint, false, null, claveLista, e.Id.ToString(), new
            {
                clave.lista, clave.spItemId, clave.version, modificadoEn = version.ModificadoEn,
                creadoPor = creador, conductorCreador, editadoPor = version.ModificadoPor, conductorEditor,
            }, ct);
            if (lista == ListaSitio.Soportes)
            {
                await _auditoria.RegistrarAparteAsync(AccionesAuditoria.SoporteSospechoso, false, null, claveLista, e.Id.ToString(), new
                {
                    spItemId = e.Id, version = version.Id, conductorId = conductorEditor, duenoId = conductorCreador,
                    motivo = "Otro usuario editó el soporte.",
                }, ct);
            }
            _log.LogWarning("Edición ajena en {Lista} #{Id} (versión {Version}): no se procesa.", lista, e.Id, version.Id);
        }
        await DetenerAsync(lista, e, creador, conductorCreador,
            ajenas.Select(a => new EdicionAjena(a.Version.Id, a.Version.ModificadoPor!.Value, a.Version.ModificadoEn)).ToList(), ajenas[^1].Numero, ct);
        return new ControlVersiones(true, null);
    }

    public const string MensajeDetenido = "Este elemento tiene un cambio que no hiciste. La administración lo está revisando.";

    /// <summary>Campo del backend donde el dueño ve el aviso: MensajeSistema solo existe en Viajes.</summary>
    public static string CampoAviso(ListaSitio lista) => lista switch
    {
        ListaSitio.Soportes => CamposSp.MotivoRechazo,
        ListaSitio.Perfiles => CamposSp.SaldoTexto,
        ListaSitio.Reportes => CamposSp.Respuesta,
        _ => CamposSp.MensajeSistema,
    };

    /// <summary>
    /// Deja el elemento en "Elementos detenidos" y le avisa al dueño en el propio elemento. Mientras
    /// siga detenido, la publicación mantiene el aviso (ver PublicadorSharePoint).
    /// </summary>
    private async Task DetenerAsync(ListaSitio lista, ElementoSp e, Guid creador, int? conductorCreador, List<EdicionAjena> ediciones, decimal ultima, CancellationToken ct)
    {
        var clave = lista.ToString();
        var detenido = await _db.ElementosDetenidosSharePoint.FirstOrDefaultAsync(d => d.Lista == clave && d.SpItemId == e.Id && d.LiberadoEn == null, ct);
        if (detenido is null || detenido.UltimaVersionAjena != ultima)
        {
            if (detenido is null)
            {
                detenido = new ElementoDetenidoSharePoint { Lista = clave, SpItemId = e.Id, CreadoPor = creador, DetenidoEn = Ahora };
                _db.ElementosDetenidosSharePoint.Add(detenido);
                if (conductorCreador is { } id) Encolar(id, "ElementoDetenido");
            }
            // Si estaba detenido por un error (H24), ahora lo que hay que revisar es la edición ajena.
            detenido.Motivo = MotivoDetencion.EdicionAjena;
            detenido.Ediciones = JsonSerializer.Serialize(ediciones);
            detenido.UltimaVersionAjena = ultima;
        }

        try
        {
            await AvisarAsync(lista, e, new Dictionary<string, object?> { [CampoAviso(lista)] = MensajeDetenido }, ct);
        }
        catch (SitioViajesException ex) when (!EsTransitorio(ex))
        {
            // El elemento queda detenido aunque no se le pueda avisar al dueño.
            _log.LogWarning(ex, "No se pudo avisar al dueño de {Lista} #{Id}.", lista, e.Id);
            await _auditoria.RegistrarAparteAsync(AccionesAuditoria.ErrorPublicacionSharePoint, false, null, clave, e.Id.ToString(),
                new { mensaje = ex.Message, codigo = ex.CodigoHttp }, ct);
        }
    }

    /// <summary>Historial del elemento que se está procesando: se pide a SharePoint una sola vez por elemento.</summary>
    private (ListaSitio Lista, int Id, IReadOnlyList<VersionSp> Versiones)? _versionesEnCurso;

    private async Task<IReadOnlyList<VersionSp>> VersionesAsync(ListaSitio lista, int id, CancellationToken ct)
    {
        if (_versionesEnCurso is { } v && v.Lista == lista && v.Id == id) return v.Versiones;
        var versiones = await _sitio.ListarVersionesAsync(lista, id, ct);
        _versionesEnCurso = (lista, id, versiones);
        return versiones;
    }

    private async Task<int?> ConductorIdAsync(Guid? entraObjectId, CancellationToken ct) =>
        entraObjectId is null ? null
            : await _db.Conductores.AsNoTracking().Where(c => c.EntraObjectId == entraObjectId).Select(c => (int?)c.Id).FirstOrDefaultAsync(ct);

    /// <summary>"3.0" → 3.0. Con otro formato no se puede saber qué se revisó: el elemento falla y no se procesa.</summary>
    private static decimal NumeroVersion(string id) =>
        decimal.TryParse(id, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var n)
            ? n : throw new InvalidOperationException($"Versión de SharePoint con formato inesperado: {id}.");

    // ------------------------------------------------------------------ auxiliares comunes

    private DateTime Ahora => _reloj.GetUtcNow().UtcDateTime;

    private async Task<Conductor?> ConductorAsync(Guid? entraObjectId, CancellationToken ct)
    {
        if (entraObjectId is not { } id) return null;
        if (!_conductores.TryGetValue(id, out var conductor))
        {
            conductor = await _db.Conductores.AsNoTracking().FirstOrDefaultAsync(c => c.EntraObjectId == id, ct);
            _conductores[id] = conductor;
        }
        return conductor;
    }

    private void Encolar(int conductorId, string motivo) => Outbox.Encolar(_db, conductorId, motivo, Ahora);

    /// <summary>
    /// Escribe campos del backend en el elemento solo si cambian su valor actual. Así un aviso que
    /// ya está escrito no se vuelve a escribir y la escritura no genera otro cambio en el delta.
    /// </summary>
    private async Task AvisarAsync(ListaSitio lista, ElementoSp e, IReadOnlyDictionary<string, object?> campos, CancellationToken ct)
    {
        var cambios = campos
            .Where(c => !MismoValor(e.Campos.GetValueOrDefault(c.Key), MapeoSharePoint.Valor(c.Value)))
            .ToDictionary(c => c.Key, c => c.Value);
        if (cambios.Count > 0)
        {
            await _sitio.ActualizarCamposAsync(lista, e.Id, cambios, ct);
        }
        _avisadosEnCurso.UnionWith(campos.Keys);
    }

    private static bool MismoValor(object? actual, object? nuevo) => (actual, nuevo) switch
    {
        (null or "", null or "") => true,
        (decimal a, decimal b) => a == b,
        _ => Equals(actual, nuevo),
    };

    /// <summary>
    /// SharePoint no debería permitir dos adjuntos con el mismo nombre en un elemento; si pasa, no
    /// se sabe cuál es cuál al descargarlos por nombre, así que la ingesta lo rechaza.
    /// </summary>
    public static bool TieneNombresRepetidos(IEnumerable<AdjuntoSp> adjuntos) =>
        adjuntos.GroupBy(a => a.Nombre, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1);

    public const string MensajeNombresRepetidos = "Hay fotos con el mismo nombre. Quita la repetida y vuelve a guardar.";

    public const string MensajeImagenDemasiadoGrande = "La imagen es demasiado grande. Toma la foto con menos resolución.";

    /// <summary>
    /// Descarga un adjunto y lo guarda en el almacén. Null si el contenido no es un tipo permitido. Si
    /// ya se descargó al precargar el elemento, devuelve lo mismo sin volver a pedirlo.
    /// </summary>
    private async Task<(string Nombre, ArchivoAlmacenado Archivo)?> GuardarAdjuntoAsync(
        ListaSitio lista, int spItemId, string nombre, string codigoConductor, int viajeId, CancellationToken ct)
    {
        var clave = (lista, spItemId, nombre, codigoConductor, viajeId);
        if (_guardadosEnCurso.TryGetValue(clave, out var guardado)) return guardado;
        guardado = await DescargarYGuardarAsync(lista, spItemId, nombre, codigoConductor, viajeId, ct);
        _guardadosEnCurso[clave] = guardado;
        return guardado;
    }

    private async Task<(string Nombre, ArchivoAlmacenado Archivo)?> DescargarYGuardarAsync(
        ListaSitio lista, int spItemId, string nombre, string codigoConductor, int viajeId, CancellationToken ct)
    {
        await using var contenido = await _sitio.DescargarAdjuntoAsync(lista, spItemId, nombre, ct);
        try
        {
            var archivo = await _almacen.GuardarAsync(codigoConductor, viajeId, contenido, ct);
            if (HashPerceptual.EsImagen(archivo.ContentType) && !_phashPorSha.ContainsKey(archivo.Sha256))
            {
                if (await HashAsync(archivo, ct) is { } phash) _phashPorSha[archivo.Sha256] = phash;
            }
            return (nombre, archivo);
        }
        catch (ArchivoNoPermitidoException ex)
        {
            _log.LogWarning("Adjunto descartado en {Lista} #{Id}: {Motivo}", lista, spItemId, ex.Message);
            _hayImagenDemasiadoGrande |= ex is ImagenDemasiadoGrandeException;
            return null;
        }
    }

    /// <summary>
    /// dHash de la foto, o null. El intento se cuenta antes de abrirla (H31). Si falla, el soporte entra sin hash:
    /// el lector vuelve a intentar abrirla y, al agotar los intentos, deja la alerta.
    /// </summary>
    private async Task<long?> HashAsync(ArchivoAlmacenado archivo, CancellationToken ct)
    {
        try
        {
            return await _aperturas.AbrirAsync(archivo.Sha256, async () =>
            {
                await using var guardado = _almacen.Abrir(archivo.RutaRelativa);
                using var memoria = new MemoryStream();
                await guardado.CopyToAsync(memoria, ct);
                return HashPerceptual.Calcular(memoria.ToArray(), _imagenes);
            }, ct);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _log.LogWarning(ex, "No se pudo calcular el hash perceptual de {Sha256}.", archivo.Sha256);
            return null;
        }
    }

    private SoporteArchivo NuevoArchivo(string nombre, ArchivoAlmacenado a, int? soporteId = null, int? viajeId = null) => new()
    {
        SoporteId = soporteId,
        ViajeId = viajeId,
        NombreArchivo = PlanillaDesdeApp.Recortar(nombre, 255) ?? "adjunto",
        ContentType = a.ContentType,
        TamanoBytes = a.TamanoBytes,
        Sha256 = a.Sha256,
        RutaAlmacen = a.RutaRelativa,
        RecibidoEn = Ahora,
        PHash = _phashPorSha.TryGetValue(a.Sha256, out var phash) ? phash : null,
    };
}

/// <summary>
/// El elemento cambió en SharePoint entre que se leyó y se tomaron los bloqueos: lo hecho se
/// descarta y se reintenta en el siguiente ciclo (transitorio).
/// </summary>
public sealed class ElementoCambiadoException(string mensaje) : Exception(mensaje);
