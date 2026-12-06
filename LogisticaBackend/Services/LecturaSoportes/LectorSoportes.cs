using System.Globalization;
using LogisticaBackend.Configuration;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Domain.Services;
using LogisticaBackend.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LogisticaBackend.Services.LecturaSoportes;

/// <summary>
/// Lee los soportes recibidos (bloque 6). Se invoca después de la ingesta, dentro del mismo ciclo:
/// 1. Busca un QR de factura electrónica de la DIAN en las fotos (ZXing.Net).
/// 2. Si no hay QR o le faltan datos, usa Azure Document Intelligence (prebuilt-invoice o
///    prebuilt-receipt). Lo que trajo el QR (por ejemplo el CUFE de la URL) se conserva.
/// 3. Llena ValorLeido, proveedor, CUFE, fecha y número de factura, FuenteLectura y
///    ConfianzaLectura y pasa a Leido. Un recibo informal queda en Leido sin lectura.
/// 4. Las señales (foto repetida, CUFE, valor distinto, fecha fuera del viaje…) ya no se guardan
///    aquí: son alertas del motor (fase 3), que se reevalúan en la misma transacción.
/// Un fallo transitorio deja el soporte en Recibido y suma un intento; al décimo pasa a Leido sin
/// lectura con la marca LecturaFallida. Se leen primero los de menos intentos.
/// 5. Abrir una foto para buscar el QR lleva su propio contador (AperturaImagenes, H31). Al tercer
///    intento sin terminar, el soporte pasa a Leido sin lectura, con la alerta A17, y no se vuelve a leer.
/// </summary>
public sealed class LectorSoportes(
    AppDbContext db,
    BloqueoViaje bloqueo,
    IAlmacenArchivos almacen,
    ILectorDocumentosAzure azure,
    TimeProvider reloj,
    IHostEnvironment entorno,
    IReevaluadorAlertas alertas,
    IOptions<LecturaOptions> opcionesLectura,
    IOptions<ImagenesOptions> opcionesImagenes,
    AperturaImagenes aperturas,
    ILogger<LectorSoportes> log)
{
    /// <summary>Fallos transitorios tolerados antes de dejar el soporte sin lectura.</summary>
    public const int MaximoIntentos = 10;

    /// <summary>Lee hasta <paramref name="maximo"/> soportes en estado Recibido. Devuelve cuántos pasaron a Leido.</summary>
    public async Task<int> LeerPendientesAsync(int maximo, CancellationToken cancellationToken = default)
    {
        // Los de menos intentos primero: un soporte atascado no frena a los nuevos. Los de un viaje ya
        // aprobado o saldado no se leen (quedan como están); si el viaje se reabre, vuelven a la cola.
        var ids = await db.Soportes.AsNoTracking()
            .Where(s => s.Estado == EstadoSoporte.Recibido
                && s.Viaje!.Estado != EstadoViaje.Aprobado && s.Viaje.Estado != EstadoViaje.Saldado)
            .OrderBy(s => s.IntentosLectura).ThenBy(s => s.Id)
            .Select(s => s.Id).Take(maximo)
            .ToListAsync(cancellationToken);

        var leidos = 0;
        foreach (var id in ids)
        {
            DatosQrDian? qr;
            try
            {
                // Fuera de la transacción de la lectura: si Azure falla, el QR ya está y la foto no se vuelve a abrir.
                qr = await BuscarQrAsync(id, cancellationToken);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && cancellationToken.IsCancellationRequested))
            {
                log.LogWarning(ex, "No se pudieron abrir las fotos del soporte {SoporteId}.", id);
                if (await CerrarSiAgotoImagenAsync(id, cancellationToken)) leidos++;
                continue;
            }

            try
            {
                // Lo externo (Azure) va primero, sin transacción ni bloqueos: LeerAsync solo cambia el
                // soporte en memoria. Después se toman el conductor y el viaje y se revisa otra vez el estado.
                if (!await LeerAsync(id, qr, cancellationToken)) continue;
                await using var transaccion = await db.Database.BeginTransactionAsync(cancellationToken);
                if (await TomarParaGuardarAsync(id, cancellationToken) is { } viajeId)
                {
                    // Si el soporte cambió desde que se cargó, el xmin lo detecta y no se guarda.
                    await db.SaveChangesAsync(cancellationToken);
                    await alertas.ReevaluarAsync(viajeId, cancellationToken);
                    await transaccion.CommitAsync(cancellationToken);
                    leidos++;
                }
                continue;
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && cancellationToken.IsCancellationRequested))
            {
                log.LogWarning(ex, "No se pudo leer el soporte {SoporteId}; se reintenta en el próximo ciclo.", id);
            }
            finally
            {
                db.ChangeTracker.Clear();
            }

            if (await RegistrarFalloAsync(id, qr, cancellationToken)) leidos++;
        }
        return leidos;
    }

    /// <summary>Lee un soporte. false si ya no estaba en Recibido.</summary>
    private async Task<bool> LeerAsync(int soporteId, DatosQrDian? qr, CancellationToken ct)
    {
        var soporte = await CargarAsync(soporteId, ct);
        if (soporte.Estado != EstadoSoporte.Recibido) return false;

        if (soporte.Tipo == TipoSoporte.ReciboInformal)
        {
            soporte.FuenteLectura = FuenteLectura.Ninguna;
        }
        else
        {
            await LeerDocumentoAsync(soporte, qr, ct);
        }

        PasarALeido(soporte);
        return true;
    }

    /// <summary>
    /// Suma un intento fallido en su propia transacción. Al llegar al tope el soporte pasa a Leido
    /// sin lectura, con la marca LecturaFallida, para que la administración lo revise a mano.
    /// Devuelve true si pasó a Leido.
    /// </summary>
    private async Task<bool> RegistrarFalloAsync(int soporteId, DatosQrDian? qr, CancellationToken ct)
    {
        try
        {
            await using var transaccion = await db.Database.BeginTransactionAsync(ct);
            if (await TomarParaGuardarAsync(soporteId, ct) is null) return false;
            var soporte = await CargarAsync(soporteId, ct);

            soporte.IntentosLectura++;
            var agotado = soporte.IntentosLectura >= MaximoIntentos;
            if (agotado)
            {
                // Con QR completo, lo único que falló fue la lectura de lo impreso: el soporte queda
                // leído por el QR y sin comparar (A08). Si no, queda sin lectura, como antes.
                if (qr is { Completo: true })
                {
                    AplicarQr(soporte, qr);
                    soporte.QrSinComparar = true;
                    PasarALeido(soporte);
                }
                else
                {
                    // Queda sin lectura: el motor deja la alerta A17.
                    soporte.FuenteLectura = FuenteLectura.Ninguna;
                    PasarALeido(soporte);
                }
            }
            await db.SaveChangesAsync(ct);
            if (agotado) await ReevaluarAsync(soporteId, ct);
            await transaccion.CommitAsync(ct);
            return agotado;
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            log.LogError(ex, "No se pudo registrar el intento fallido del soporte {SoporteId}.", soporteId);
            return false;
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    /// <summary>Fase 3: las alertas del viaje del soporte se reevalúan en la misma transacción que la lectura.</summary>
    private async Task<IReadOnlyList<CambioAlerta>> ReevaluarAsync(int soporteId, CancellationToken ct)
    {
        var viajeId = await db.Soportes.Where(s => s.Id == soporteId).Select(s => s.ViajeId).FirstAsync(ct);
        return await alertas.ReevaluarAsync(viajeId, ct);
    }

    /// <summary>
    /// Orden único: toma el conductor y el viaje del soporte y, ya con eso tomado, revisa que el soporte
    /// siga en Recibido y que el viaje no esté aprobado ni saldado. Devuelve el viaje, o null si no se guarda.
    /// </summary>
    private async Task<int?> TomarParaGuardarAsync(int soporteId, CancellationToken ct)
    {
        var viajeId = await db.Soportes.AsNoTracking().Where(s => s.Id == soporteId).Select(s => s.ViajeId).FirstAsync(ct);
        await bloqueo.TomarViajeAsync(viajeId, ct);
        var actual = await db.Soportes.AsNoTracking().Where(s => s.Id == soporteId)
            .Select(s => new { s.Estado, EstadoViaje = s.Viaje!.Estado }).FirstAsync(ct);
        if (actual.Estado != EstadoSoporte.Recibido) return null;
        if (actual.EstadoViaje is EstadoViaje.Aprobado or EstadoViaje.Saldado)
        {
            log.LogInformation("El soporte {SoporteId} no se lee: su viaje ya está aprobado o saldado.", soporteId);
            return null;
        }
        return viajeId;
    }

    private Task<Soporte> CargarAsync(int soporteId, CancellationToken ct) =>
        db.Soportes.Include(s => s.Archivos).Include(s => s.Viaje).FirstAsync(s => s.Id == soporteId, ct);

    private void PasarALeido(Soporte soporte)
    {
        soporte.Estado = EstadoSoporte.Leido;
        Outbox.Encolar(db, soporte.Viaje!.ConductorId, "SoporteLeido", reloj.GetUtcNow().UtcDateTime);
    }

    private async Task LeerDocumentoAsync(Soporte soporte, DatosQrDian? qr, CancellationToken ct)
    {
        // Las fotos originales primero (las que llegaron con el soporte).
        var archivos = soporte.Archivos.OrderBy(a => a.RecibidoEn).ThenBy(a => a.Id).ToList();

        if (qr is { Completo: true })
        {
            AplicarQr(soporte, qr);
            await LeerImpresoAsync(soporte, archivos, ct);
            return;
        }

        if (!azure.Disponible && entorno.IsProduction())
        {
            // En Production la app no arranca sin Azure (ver ValidadorAzureOcrOptions); si aun así
            // falta, se reintenta en vez de dejar el soporte sin lectura.
            throw new InvalidOperationException("Azure Document Intelligence no está configurado.");
        }

        LecturaAzure? lectura = null;
        if (azure.Disponible && archivos.Count > 0)
        {
            await using var contenido = almacen.Abrir(archivos[0].RutaAlmacen);
            lectura = await azure.LeerAsync(contenido, soporte.Tipo, ct);
        }

        if (lectura is not null)
        {
            // Lo que trajo el QR manda sobre lo de Azure (es el dato firmado de la factura).
            var nitAzure = NitDian.Separar(lectura.Proveedor);
            var nit = qr?.NitEmisor ?? nitAzure?.Nit;
            var dv = qr?.NitEmisor is not null ? qr.DvEmisor : nitAzure is { } n ? n.DvEscrito ?? NitDian.CalcularDv(n.Nit) : null;
            Aplicar(soporte, new Lectura(qr?.ValorTotal ?? lectura.Valor, nit, dv, lectura.NombreProveedor, qr?.Cufe,
                qr?.Fecha ?? lectura.Fecha, qr?.NumeroFactura ?? lectura.Numero), FuenteLectura.Azure, lectura.Confianza);
            soporte.NitComprador = qr?.NitComprador ?? NitDian.Separar(lectura.Comprador)?.Nit;
            // Con QR, lo que Azure leyó es "lo impreso": se guarda para compararlo con el QR (A08).
            if (qr is not null) Impreso(soporte, lectura);
        }
        else if (qr is not null)
        {
            // QR incompleto y Azure sin resultado: se guarda lo que haya.
            Aplicar(soporte, new Lectura(qr.ValorTotal, qr.NitEmisor, qr.DvEmisor, null, qr.Cufe, qr.Fecha, qr.NumeroFactura), FuenteLectura.QR, confianza: null);
            soporte.NitComprador = qr.NitComprador;
        }
        else
        {
            soporte.FuenteLectura = FuenteLectura.Ninguna;
        }
    }

    /// <summary>
    /// Si alguna foto del soporte agotó los intentos de abrirse, pasa a Leido sin lectura y con la alerta A17.
    /// Devuelve true si pasó a Leido.
    /// </summary>
    private async Task<bool> CerrarSiAgotoImagenAsync(int soporteId, CancellationToken ct)
    {
        try
        {
            await using var transaccion = await db.Database.BeginTransactionAsync(ct);
            if (await TomarParaGuardarAsync(soporteId, ct) is null) return false;
            var soporte = await CargarAsync(soporteId, ct);
            var hashes = soporte.Archivos.Select(a => a.Sha256).ToList();
            if (!await db.AperturasImagen.AnyAsync(a => hashes.Contains(a.Sha256) && a.Intentos >= AperturaImagen.MaximoIntentos, ct))
            {
                return false;
            }
            soporte.FuenteLectura = FuenteLectura.Ninguna;
            PasarALeido(soporte);
            await db.SaveChangesAsync(ct);
            await ReevaluarAsync(soporteId, ct);
            await transaccion.CommitAsync(ct);
            return true;
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            log.LogError(ex, "No se pudo cerrar el soporte {SoporteId}, que agotó los intentos de abrir sus fotos.", soporteId);
            return false;
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    private async Task<DatosQrDian?> BuscarQrAsync(int soporteId, CancellationToken ct)
    {
        var archivos = await db.SoporteArchivos.AsNoTracking()
            .Where(a => a.SoporteId == soporteId && a.Soporte!.Tipo != TipoSoporte.ReciboInformal)
            .OrderBy(a => a.RecibidoEn).ThenBy(a => a.Id).ToListAsync(ct);
        foreach (var archivo in archivos.Where(a => DecodificadorQr.PuedeLeer(a.ContentType)))
        {
            var texto = await aperturas.AbrirAsync(archivo.Sha256,
                async () => DecodificadorQr.Leer(await LeerBytesAsync(archivo.RutaAlmacen, ct), opcionesImagenes.Value), ct);
            if (QrFacturaDian.Interpretar(texto) is { } datos) return datos;
        }
        return null;
    }

    private static void AplicarQr(Soporte soporte, DatosQrDian qr)
    {
        Aplicar(soporte, new Lectura(qr.ValorTotal, qr.NitEmisor, qr.DvEmisor, null, qr.Cufe, qr.Fecha, qr.NumeroFactura), FuenteLectura.QR, confianza: 1m);
        soporte.NitComprador = qr.NitComprador;
    }

    /// <summary>
    /// Lectura doble (fase 3, A08): una factura con QR completo también se lee con Azure para guardar
    /// lo impreso y compararlo con el QR. Un fallo transitorio de Azure se propaga: el soporte se
    /// vuelve a leer en el siguiente ciclo con el mismo contador de intentos y el mismo tope. Un
    /// rechazo permanente (Azure devuelve null) deja el soporte leído por el QR y "sin comparar".
    /// </summary>
    private async Task LeerImpresoAsync(Soporte soporte, IReadOnlyList<SoporteArchivo> archivos, CancellationToken ct)
    {
        if (!opcionesLectura.Value.CompararQrConAzure || !azure.Disponible || archivos.Count == 0) return;
        await using var contenido = almacen.Abrir(archivos[0].RutaAlmacen);
        var lectura = await azure.LeerAsync(contenido, soporte.Tipo, ct);
        if (lectura is null)
        {
            soporte.QrSinComparar = true;
            log.LogWarning("Azure rechazó lo impreso del soporte {SoporteId}; queda sin comparar con el QR.", soporte.Id);
            return;
        }
        Impreso(soporte, lectura);
    }

    private static void Impreso(Soporte s, LecturaAzure l)
    {
        s.ValorImpreso = l.Valor is { } v ? CalculadoraLiquidacion.Redondear(v) : null;
        s.NitImpreso = NitDian.Separar(l.Proveedor)?.Nit is { Length: <= 15 } nit ? nit : null;
        s.FechaImpresa = l.Fecha;
        s.NitComprador ??= NitDian.Separar(l.Comprador)?.Nit;
    }

    private sealed record Lectura(decimal? Valor, string? Nit, int? Dv, string? Nombre, string? Cufe, DateOnly? Fecha, string? Numero);

    private static void Aplicar(Soporte s, Lectura l, FuenteLectura fuente, decimal? confianza)
    {
        s.ValorLeido = l.Valor is { } v ? CalculadoraLiquidacion.Redondear(v) : null;
        s.NitProveedor = l.Nit is { Length: <= 15 } ? l.Nit : null;
        s.DvProveedor = s.NitProveedor is not null && l.Dv is { } d ? d.ToString(CultureInfo.InvariantCulture) : null;
        s.NombreProveedor = Recortar(l.Nombre, 200);
        s.Cufe = Recortar(l.Cufe, 120);
        s.FechaFactura = l.Fecha;
        s.NumeroFactura = Recortar(l.Numero, 50);
        s.FuenteLectura = fuente;
        s.ConfianzaLectura = confianza is { } c ? Math.Clamp(Math.Round(c, 4), 0m, 1m) : null;
    }


    private async Task<byte[]> LeerBytesAsync(string ruta, CancellationToken ct)
    {
        await using var archivo = almacen.Abrir(ruta);
        using var memoria = new MemoryStream();
        await archivo.CopyToAsync(memoria, ct);
        return memoria.ToArray();
    }

    private static string? Recortar(string? texto, int maximo) =>
        string.IsNullOrWhiteSpace(texto) ? null : texto.Trim() is var t && t.Length > maximo ? t[..maximo] : texto.Trim();
}
