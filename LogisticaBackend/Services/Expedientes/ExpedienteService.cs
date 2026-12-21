using LogisticaBackend.Configuration;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SkiaSharp;

namespace LogisticaBackend.Services.Expedientes;

public interface IExpedienteService
{
    /// <summary>
    /// Genera el expediente de un viaje aprobado en modo Soportes que lo tiene pendiente: JSON
    /// canónico, su SHA-256 y el PDF en el almacén, en una transacción, y quita la marca de pendiente.
    /// Devuelve null si no había nada que generar (otro proceso ya lo hizo, o el viaje no aplica).
    /// </summary>
    Task<ExpedienteViaje?> GenerarAsync(int viajeId, CancellationToken cancellationToken = default);

    /// <summary>Reintenta los expedientes pendientes, cada uno por separado. Devuelve cuántos se generaron.</summary>
    Task<int> GenerarPendientesAsync(CancellationToken cancellationToken = default);
}

public sealed class ExpedienteService(
    AppDbContext db,
    BloqueoViaje bloqueo,
    IAlmacenArchivos almacen,
    IConciliacionService conciliacion,
    IAuditoriaService auditoria,
    TimeProvider reloj,
    IOptions<ImagenesOptions> imagenes,
    AperturaImagenes aperturas,
    ILogger<ExpedienteService> log) : IExpedienteService
{
    /// <summary>Ancho máximo de las miniaturas del PDF, en pixeles.</summary>
    public const int AnchoMiniatura = 480;

    public async Task<ExpedienteViaje?> GenerarAsync(int viajeId, CancellationToken cancellationToken = default)
    {
        await using var transaccion = await db.Database.BeginTransactionAsync(cancellationToken);
        // Orden único: el conductor y después el viaje. La aprobación y la tarea de reintentos no generan
        // dos veces el mismo número, y el estado que se revisa abajo es el final.
        await bloqueo.TomarViajeAsync(viajeId, cancellationToken);

        var viaje = await db.Viajes.Include(v => v.Conductor).Include(v => v.Vehiculo).Include(v => v.Traslados)
            .FirstOrDefaultAsync(v => v.Id == viajeId, cancellationToken);
        if (viaje is null || !viaje.ExpedientePendiente || viaje.ModoLiquidacion != ModoLiquidacion.Soportes
            || viaje.Estado is not (EstadoViaje.Aprobado or EstadoViaje.Saldado) || viaje.AprobadoEn is null)
        {
            return null;
        }

        var numero = (await db.ExpedientesViaje.Where(e => e.ViajeId == viajeId).MaxAsync(e => (int?)e.Numero, cancellationToken) ?? 0) + 1;
        var datos = await DatosAsync(viaje, numero, cancellationToken);
        var json = JsonExpediente.Serializar(datos);
        var sha256 = JsonExpediente.Sha256(json);
        var pdf = PdfExpediente.Generar(datos, sha256, await MiniaturasAsync(viajeId, cancellationToken));

        // El almacén valida el tipo por los bytes, nombra el archivo por su SHA-256 y nunca sobrescribe.
        using var contenido = new MemoryStream(pdf, writable: false);
        var guardado = await almacen.GuardarAsync(viaje.Conductor!.Codigo, viajeId, contenido, cancellationToken);

        var expediente = new ExpedienteViaje
        {
            ViajeId = viajeId,
            Numero = numero,
            Json = json,
            Sha256Json = sha256,
            RutaPdf = guardado.RutaRelativa,
            Sha256Pdf = guardado.Sha256,
            TamanoPdf = guardado.TamanoBytes,
            GeneradoEn = reloj.GetUtcNow().UtcDateTime,
        };
        db.ExpedientesViaje.Add(expediente);
        viaje.ExpedientePendiente = false;
        await db.SaveChangesAsync(cancellationToken);
        db.Auditoria.Add(auditoria.Crear(AccionesAuditoria.ExpedienteGenerado, true, null, "Viaje", viajeId.ToString(),
            new { viajeId, expedienteId = expediente.Id, numero, sha256Json = sha256, sha256Pdf = guardado.Sha256 }));
        await db.SaveChangesAsync(cancellationToken);
        await transaccion.CommitAsync(cancellationToken);
        return expediente;
    }

    public async Task<int> GenerarPendientesAsync(CancellationToken cancellationToken = default)
    {
        var ids = await db.Viajes.AsNoTracking().Where(v => v.ExpedientePendiente).OrderBy(v => v.Id).Select(v => v.Id).ToListAsync(cancellationToken);
        var generados = 0;
        foreach (var id in ids)
        {
            try
            {
                if (await GenerarAsync(id, cancellationToken) is not null) generados++;
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && cancellationToken.IsCancellationRequested))
            {
                log.LogWarning(ex, "No se pudo generar el expediente del viaje {ViajeId}; queda pendiente.", id);
            }
            finally
            {
                db.ChangeTracker.Clear();
            }
        }
        return generados;
    }

    private async Task<DatosExpediente> DatosAsync(Viaje v, int numero, CancellationToken ct)
    {
        var soportes = await db.Soportes.AsNoTracking().Include(s => s.Archivos)
            .Where(s => s.ViajeId == v.Id && s.Estado == EstadoSoporte.Aceptado)
            .OrderBy(s => s.Id).ToListAsync(ct);
        var justificaciones = await db.JustificacionesSinSoporte.AsNoTracking()
            .Where(j => j.ViajeId == v.Id && j.AnuladaEn == null).OrderBy(j => j.Id).ToListAsync(ct);
        var alertas = await db.AlertasViaje.AsNoTracking().Where(a => a.ViajeId == v.Id).OrderBy(a => a.Id).ToListAsync(ct);
        var r = await conciliacion.CalcularAsync(v.Id, v.Flete, ct);
        var cierreId = await db.MovimientosSaldo.AsNoTracking()
            .Where(m => m.ViajeId == v.Id && m.Tipo == TipoMovimientoSaldo.CierreViaje)
            .OrderByDescending(m => m.Id).Select(m => (long?)m.Id).FirstOrDefaultAsync(ct);
        var aprobador = v.AprobadoPorUsuarioId is { } u
            ? await db.Users.AsNoTracking().Where(x => x.Id == u).Select(x => x.NombreCompleto).FirstOrDefaultAsync(ct)
            : null;

        return new DatosExpediente(
            JsonExpediente.VersionFormato,
            numero,
            new ExpedienteDatosViaje(v.Id, v.SpItemId, new ExpedienteConductor(v.ConductorId, v.Conductor!.Codigo, v.Conductor.NombreCompleto),
                v.VehiculoId, v.Vehiculo!.Placa, v.Origen, v.Destino, v.Cliente, v.Manifiesto, v.Flete, v.FechaInicio, v.FechaFin,
                v.ModoLiquidacion.ToString()),
            soportes.Select(s => new ExpedienteSoporte(s.Id, s.SpItemId, s.Tipo.ToString(),
                Domain.Services.ConciliacionViaje.Categoria(s.CategoriaCorregida ?? s.CategoriaConductor), s.CategoriaConductor,
                s.ValorConductor, s.ValorLeido, s.ValorAceptado ?? 0m, s.JustificacionAceptacion, s.NombreProveedor, s.NitProveedor, s.DvProveedor,
                s.Cufe, s.NumeroFactura, s.FechaFactura, s.FuenteLectura.ToString(), s.EditadoDespuesDeEnviar, s.AceptadoPorUsuarioId, Utc(s.AceptadoEn),
                s.Archivos.OrderBy(a => a.Id).Select(a => new ExpedienteFoto(a.Id, a.Sha256, a.ContentType)).ToList(),
                s.Origen.ToString(), s.CanalRecepcion?.ToString(), s.CargadoPorUsuarioId, Utc(s.CargadoEn))).ToList(),
            v.Traslados.OrderBy(t => t.Id).Select(t => new ExpedienteTraslado(t.Id, t.Fecha, t.Valor, t.Medio.ToString())).ToList(),
            justificaciones.Select(j => new ExpedienteJustificacion(j.Id, j.Categoria, j.Valor, j.Texto, j.CreadaPorUsuarioId, Utc(j.CreadaEn))).ToList(),
            new ExpedienteConciliacion(
                r.Categorias.Select(c => new ExpedienteCategoria(c.Categoria, c.Declarado, c.Soportado, c.PorRegla, c.Diferencia, c.Justificado, c.PorJustificar)).ToList(),
                r.TotalDeclarado, r.TotalSoportado, r.Porcentaje, r.TotalJustificado, r.Calculado, r.TotalTraslados, r.SaldoViajeCalculado,
                r.TotalGastosEscrito, r.SaldoNuevoDeclarado),
            alertas.Select(a => new ExpedienteAlerta(a.Id, a.Codigo, a.Clave, a.Nivel.ToString(), a.Estado.ToString(), a.Detalle, a.SoporteId,
                a.DecididaPor, Utc(a.DecididaEn), a.Comentario)).ToList(),
            new ExpedienteAprobacion(v.AprobadoPorUsuarioId, aprobador, Utc(v.AprobadoEn!.Value), v.Semaforo.ToString(), v.JustificacionAprobacion,
                v.SaldoViaje ?? 0m, cierreId));
    }

    /// <summary>Miniaturas JPEG de las fotos JPEG y PNG de los soportes aceptados. Una foto que no se puede leer se omite (queda en el log).</summary>
    private async Task<List<MiniaturaExpediente>> MiniaturasAsync(int viajeId, CancellationToken ct)
    {
        var fotos = await db.SoporteArchivos.AsNoTracking()
            .Where(a => a.SoporteId != null && a.Soporte!.ViajeId == viajeId && a.Soporte.Estado == EstadoSoporte.Aceptado
                && (a.ContentType == "image/jpeg" || a.ContentType == "image/png"))
            .OrderBy(a => a.SoporteId).ThenBy(a => a.Id)
            .Select(a => new { a.Id, SoporteId = a.SoporteId!.Value, a.RutaAlmacen, a.Sha256 })
            .ToListAsync(ct);

        var miniaturas = new List<MiniaturaExpediente>();
        foreach (var foto in fotos)
        {
            try
            {
                var miniatura = await aperturas.AbrirAsync(foto.Sha256, async () =>
                {
                    await using var archivo = almacen.Abrir(foto.RutaAlmacen);
                    using var memoria = new MemoryStream();
                    await archivo.CopyToAsync(memoria, ct);
                    return Miniatura(memoria.ToArray(), imagenes.Value);
                }, ct);
                if (miniatura is not null) miniaturas.Add(new MiniaturaExpediente(foto.SoporteId, miniatura));
            }
            catch (IOException ex)
            {
                log.LogWarning(ex, "La foto {ArchivoId} no está en el almacén; el expediente sale sin su miniatura.", foto.Id);
            }
            catch (ImagenAgotadaException)
            {
                log.LogWarning("La foto {ArchivoId} agotó los intentos de abrirse; el expediente sale sin su miniatura.", foto.Id);
            }
        }
        return miniaturas;
    }

    public static byte[]? Miniatura(byte[] imagen, ImagenesOptions? topes = null)
    {
        // Ya reducida (H31). El lado es amplio para que una foto muy alta y angosta conserve el ancho de la miniatura.
        using var original = ImagenSegura.Decodificar(imagen, AnchoMiniatura * 4, topes);
        if (original is null) return null;
        var ancho = Math.Min(AnchoMiniatura, original.Width);
        var alto = Math.Max(1, (int)Math.Round(original.Height * (ancho / (double)original.Width)));
        using var reducida = original.Resize(new SKImageInfo(ancho, alto), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        if (reducida is null) return null;
        using var img = SKImage.FromBitmap(reducida);
        using var jpeg = img.Encode(SKEncodedImageFormat.Jpeg, 70);
        return jpeg.ToArray();
    }

    private static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);
    private static DateTime? Utc(DateTime? d) => d is { } x ? Utc(x) : null;
}

/// <summary>Reintenta los expedientes pendientes cada 10 minutos. Se apaga con Expediente:ReintentosActivos = false.</summary>
public sealed class ExpedientesPendientesWorker(IServiceScopeFactory scopes, ILogger<ExpedientesPendientesWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var temporizador = new PeriodicTimer(TimeSpan.FromMinutes(10));
        while (await temporizador.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var generados = await scope.ServiceProvider.GetRequiredService<IExpedienteService>().GenerarPendientesAsync(stoppingToken);
                if (generados > 0) log.LogInformation("Se generaron {Expedientes} expedientes pendientes.", generados);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogError(ex, "Falló el reintento de expedientes pendientes.");
            }
        }
    }
}
