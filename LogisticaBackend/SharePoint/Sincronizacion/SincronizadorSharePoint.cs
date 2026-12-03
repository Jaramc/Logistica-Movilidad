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
        PublicadorSharePoint publicador, IReevaluadorAlertas alertas, AperturaImagenes aperturas, IOptions<ImagenesOptions> imagenes)
    {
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

    /// <summary>Procesa un elemento en su propia transacción. Devuelve null si salió bien.</summary>
    /// <param name="liberadoId">Fila de elementos_detenidos que se procesa tras liberarla; se marca en la misma transacción.</param>
    private async Task<(string Mensaje, bool Transitorio)?> ProcesarEnTransaccionAsync(ListaSitio lista, ElementoSp elemento, CancellationToken ct, long? liberadoId = null)
    {
        _hayImagenDemasiadoGrande = false;
        _versionesEnCurso = null; // el historial se vuelve a pedir para cada elemento y cada ciclo
        await using var transaccion = await _db.Database.BeginTransactionAsync(ct);
        try
        {
            await ProcesarElementoAsync(lista, elemento, transaccion, ct, liberadoId is not null);
            if (liberadoId is { } id) (await _db.ElementosDetenidosSharePoint.SingleAsync(d => d.Id == id, ct)).ProcesadoEn = Ahora;
            await _db.SaveChangesAsync(ct);
            // Fase 3: las alertas del viaje afectado (y su auditoría) en la misma transacción.
            if (await ViajeDelElementoAsync(lista, elemento.Id, ct) is { } viajeId)
                await _alertas.ReevaluarAsync(viajeId, ct);
            await transaccion.CommitAsync(ct);
            return null;
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            await transaccion.RollbackAsync(CancellationToken.None);
            var transitorio = ex is SitioViajesException s && EsTransitorio(s);
            var mensaje = $"{lista} #{elemento.Id}: {ex.Message}";
            _log.LogWarning(ex, "Error al sincronizar el elemento {Id} de {Lista}.", elemento.Id, lista);
            await _auditoria.RegistrarAparteAsync(AccionesAuditoria.ErrorSincronizacionSharePoint, false, null, lista.ToString(), elemento.Id.ToString(),
                new { mensaje = ex.Message, tipo = ex.GetType().Name, transitorio }, CancellationToken.None);
            return (mensaje, transitorio);
        }
        finally
        {
            _db.ChangeTracker.Clear();
        }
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

    /// <summary>Descarga un adjunto y lo guarda en el almacén. Null si el contenido no es un tipo permitido.</summary>
    private async Task<(string Nombre, ArchivoAlmacenado Archivo)?> GuardarAdjuntoAsync(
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
