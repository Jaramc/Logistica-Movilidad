using System.Text.Json;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Domain.Services;
using LogisticaBackend.DTOs;
using LogisticaBackend.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace LogisticaBackend.SharePoint.Sincronizacion;

public sealed partial class SincronizadorSharePoint
{
    // ------------------------------------------------------------------ Perfiles

    private async Task ProcesarPerfilAsync(ElementoSp e, CancellationToken ct)
    {
        var conductor = await ConductorAsync(e.CreadoPor, ct);
        if (conductor is null)
        {
            await AvisarAsync(ListaSitio.Perfiles, e, new Dictionary<string, object?> { [CamposSp.SaldoTexto] = MensajeSinVinculo }, ct);
            return;
        }

        var perfil = await _db.PerfilesSharePoint.FirstOrDefaultAsync(p => p.ConductorId == conductor.Id, ct);
        if (perfil?.SpItemId == e.Id) return;

        // Si el conductor creó varios perfiles vale el más antiguo (los ids de SharePoint son crecientes).
        if (perfil is not null && perfil.SpItemId < e.Id) return;

        var anterior = perfil?.SpItemId;
        if (perfil is null)
        {
            _db.PerfilesSharePoint.Add(new PerfilSharePoint { ConductorId = conductor.Id, SpItemId = e.Id });
        }
        else
        {
            perfil.SpItemId = e.Id;
        }
        Encolar(conductor.Id, "PerfilVinculado");
        _auditoria.Registrar(AccionesAuditoria.PerfilSharePointVinculado, true, null, "Conductor", conductor.Id.ToString(),
            new { spItemId = e.Id, anterior });
    }

    // ------------------------------------------------------------------ Viajes

    private Task AvisarViajeAsync(ElementoSp e, string mensaje, CancellationToken ct) =>
        AvisarAsync(ListaSitio.Viajes, e, new Dictionary<string, object?> { [CamposSp.MensajeSistema] = mensaje }, ct);

    private async Task ProcesarViajeAsync(ElementoSp e, IDbContextTransaction tx, CancellationToken ct)
    {
        var sp = MapeoSharePoint.AViaje(e);
        var viaje = await _db.Viajes.FirstOrDefaultAsync(v => v.SpItemId == e.Id, ct);
        if (viaje is not null)
        {
            // Ya existe: solo interesa el envío a revisión. Lo demás (incluidas las escrituras del
            // backend en IdSistema, MensajeSistema…) no cambia nada en el sistema.
            if (sp.EstadoApp == CamposSp.EstadoAppEnviadoARevision && viaje.Estado == EstadoViaje.Abierto)
            {
                var dueno = await _db.Conductores.AsNoTracking().FirstAsync(c => c.Id == viaje.ConductorId, ct);
                await EnviarARevisionAsync(viaje, dueno, e, sp, tx, ct);
            }
            return;
        }

        var conductor = await ConductorAsync(e.CreadoPor, ct);
        if (conductor is null)
        {
            await AvisarViajeAsync(e, MensajeSinVinculo, ct);
            return;
        }
        if (!conductor.Activo)
        {
            await AvisarViajeAsync(e, "Tu cuenta está inactiva. Avisa a la administración.", ct);
            return;
        }

        var vehiculo = await VehiculoDeItemAsync(sp.PlacaId, ct);
        if (vehiculo is null || !vehiculo.Activo)
        {
            await AvisarViajeAsync(e, "La placa elegida no existe o no está activa.", ct);
            return;
        }
        if (sp.FechaInicio is not { } fechaInicio)
        {
            await AvisarViajeAsync(e, "Falta la fecha de inicio del viaje.", ct);
            return;
        }

        // Mismas reglas que "Abrir viaje" en el panel.
        var dto = new AbrirViajeDto(conductor.Id, vehiculo.Id, sp.Origen ?? "", sp.Destino ?? "", sp.Cliente ?? "", sp.Manifiesto, sp.Flete ?? 0m, fechaInicio);
        var validacion = await _validadorViaje.ValidateAsync(dto, ct);
        if (!validacion.IsValid)
        {
            await AvisarViajeAsync(e, string.Join(" ", validacion.Errors.Select(x => x.ErrorMessage).Distinct()), ct);
            return;
        }
        if (sp.AnticipoDeclarado is < 0 || sp.AnticipoDeclarado > _reglas.TopeValorMonetario)
        {
            await AvisarViajeAsync(e, $"El anticipo debe estar entre 0 y {_reglas.TopeValorMonetario:N0}.", ct);
            return;
        }
        if (await ViajeAbiertoDelConductorAsync(conductor.Id, ct) is { } abierto)
        {
            await AvisarViajeAsync(e, MensajeViajeAbierto(abierto), ct);
            return;
        }
        if (await _db.Viajes.AnyAsync(v => v.VehiculoId == vehiculo.Id && (v.Estado == EstadoViaje.Abierto || v.Estado == EstadoViaje.EnRevision), ct))
        {
            await AvisarViajeAsync(e, $"La placa {vehiculo.Placa} ya tiene un viaje abierto o en revisión.", ct);
            return;
        }

        viaje = new Viaje
        {
            ConductorId = conductor.Id,
            VehiculoId = vehiculo.Id,
            Origen = dto.Origen.Trim(),
            Destino = dto.Destino.Trim(),
            Cliente = dto.Cliente.Trim(),
            Manifiesto = string.IsNullOrWhiteSpace(dto.Manifiesto) ? null : dto.Manifiesto.Trim(),
            Flete = CalculadoraLiquidacion.Redondear(dto.Flete),
            AnticipoDeclarado = sp.AnticipoDeclarado is { } a ? CalculadoraLiquidacion.Redondear(a) : null,
            FechaInicio = fechaInicio,
            Estado = EstadoViaje.Abierto,
            SpItemId = e.Id,
            // Los viajes de la app se liquidan con los soportes (fase 3).
            ModoLiquidacion = ModoLiquidacion.Soportes,
            CanalCreacion = CanalCreacionViaje.AppConductor,
        };
        _db.Viajes.Add(viaje);

        // Punto de guardado: si el panel abrió otro viaje en este instante, el índice único lo
        // rechaza y se avisa al conductor sin abortar la transacción.
        await tx.CreateSavepointAsync("viaje", ct);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            await tx.RollbackToSavepointAsync("viaje", CancellationToken.None);
            _db.Entry(viaje).State = EntityState.Detached;
            // Si fue la oficina la que abrió el viaje del conductor, se le dice cuál; si no, el mensaje general.
            await AvisarViajeAsync(e, await ViajeAbiertoDelConductorAsync(conductor.Id, ct) is { } ganador
                ? MensajeViajeAbierto(ganador) : "Ya hay un viaje abierto o en revisión para ti o para esa placa.", ct);
            return;
        }

        Encolar(conductor.Id, "ViajeAbiertoDesdeApp");
        _auditoria.Registrar(AccionesAuditoria.ViajeAbiertoDesdeApp, true, null, "Viaje", viaje.Id.ToString(),
            new { spItemId = e.Id, viaje.ConductorId, viaje.VehiculoId });

        // Si el conductor lo abrió y lo envió antes de que corriera la sincronización.
        if (sp.EstadoApp == CamposSp.EstadoAppEnviadoARevision)
        {
            await EnviarARevisionAsync(viaje, conductor, e, sp, tx, ct);
        }
    }

    private sealed record ViajeAbierto(CanalCreacionViaje Canal, string Placa, string Origen, string Destino);

    private Task<ViajeAbierto?> ViajeAbiertoDelConductorAsync(int conductorId, CancellationToken ct) =>
        _db.Viajes.AsNoTracking()
            .Where(v => v.ConductorId == conductorId && (v.Estado == EstadoViaje.Abierto || v.Estado == EstadoViaje.EnRevision))
            .Select(v => new ViajeAbierto(v.CanalCreacion, v.Vehiculo!.Placa, v.Origen, v.Destino))
            .FirstOrDefaultAsync(ct);

    /// <summary>
    /// Mensaje al conductor que intenta abrir un viaje teniendo otro abierto. Si lo abrió la oficina, se le dice
    /// cuál y qué hacer, en vez de un error técnico.
    /// </summary>
    private static string MensajeViajeAbierto(ViajeAbierto v) => v.Canal == CanalCreacionViaje.Panel
        ? $"La oficina ya tiene abierto tu viaje {v.Placa} {v.Origen} → {v.Destino}. Envía tus soportes a la oficina o pide que lo cierren."
        : "Ya tienes un viaje abierto o en revisión. Debe cerrarse antes de abrir otro.";

    private async Task<Vehiculo?> VehiculoDeItemAsync(int? placaItemId, CancellationToken ct)
    {
        if (placaItemId is not { } id) return null;
        if (_placasPorItem is null || !_placasPorItem.ContainsKey(id))
        {
            var placas = await _sitio.ListarPlacasAsync(ct);
            _placasPorItem = placas.ToDictionary(p => p.Value, p => p.Key);
        }
        if (!_placasPorItem.TryGetValue(id, out var placa)) return null;
        var normalizada = Placa.Normalizar(placa);
        return await _db.Vehiculos.AsNoTracking().FirstOrDefaultAsync(v => v.Placa == normalizada, ct);
    }

    private async Task EnviarARevisionAsync(Viaje viaje, Conductor conductor, ElementoSp e, ViajeSp sp, IDbContextTransaction tx, CancellationToken ct)
    {
        var adjuntos = await AdjuntosAsync(ListaSitio.Viajes, e.Id, ct);
        if (adjuntos.Count == 0)
        {
            await AvisarViajeAsync(e, "Adjunta la foto de la planilla para enviar el viaje a revisión.", ct);
            return;
        }
        if (TieneNombresRepetidos(adjuntos))
        {
            await AvisarViajeAsync(e, MensajeNombresRepetidos, ct);
            return;
        }

        var guardados = new List<(string Nombre, Interfaces.ArchivoAlmacenado Archivo)>();
        foreach (var adjunto in adjuntos)
        {
            if (await GuardarAdjuntoAsync(ListaSitio.Viajes, e.Id, adjunto.Nombre, conductor.Codigo, viaje.Id, ct) is { } g) guardados.Add(g);
        }
        if (guardados.Count == 0)
        {
            await AvisarViajeAsync(e, _hayImagenDemasiadoGrande ? MensajeImagenDemasiadoGrande
                : "La foto de la planilla no es válida. Usa JPG, PNG, HEIC o PDF de hasta 15 MB.", ct);
            return;
        }

        var conocidos = await _db.SoporteArchivos.Where(a => a.ViajeId == viaje.Id).Select(a => a.Sha256).ToListAsync(ct);
        foreach (var (nombre, archivo) in guardados.DistinctBy(g => g.Archivo.Sha256).Where(g => !conocidos.Contains(g.Archivo.Sha256)))
        {
            _db.SoporteArchivos.Add(NuevoArchivo(nombre, archivo, viajeId: viaje.Id));
        }
        // La fecha de fin que puso el conductor va antes de la planilla, para que el borrador la use.
        if (sp.FechaFin is { } fin && fin >= viaje.FechaInicio) viaje.FechaFin = fin;
        await _db.SaveChangesAsync(ct);

        var conPlanilla = await _db.Planillas.AnyAsync(p => p.ViajeId == viaje.Id, ct)
            || await CrearPlanillaBorradorAsync(viaje, conductor, guardados[0].Archivo.RutaRelativa, tx, ct);

        viaje.Estado = EstadoViaje.EnRevision;
        await _db.SaveChangesAsync(ct);

        Encolar(conductor.Id, "ViajeEnviadoARevision");
        _auditoria.Registrar(AccionesAuditoria.ViajeEnviadoARevisionDesdeApp, true, null, "Viaje", viaje.Id.ToString(),
            new { spItemId = e.Id, archivos = guardados.Count, conPlanilla });
    }

    /// <summary>
    /// Lee la planilla con el lector que ya existe y la guarda en borrador. Si el OCR falla o los
    /// datos no caben, el viaje igual pasa a revisión sin planilla: la administración la carga
    /// desde el panel con la foto guardada.
    /// </summary>
    private async Task<bool> CrearPlanillaBorradorAsync(Viaje viaje, Conductor conductor, string rutaFoto, IDbContextTransaction tx, CancellationToken ct)
    {
        await tx.CreateSavepointAsync("planilla", ct);
        PlanillaViaje? planilla = null;
        try
        {
            var lectura = await OcrPlanillaAsync(rutaFoto, ct);
            var placa = await _db.Vehiculos.Where(v => v.Id == viaje.VehiculoId).Select(v => v.Placa).FirstAsync(ct);
            var saldoAnterior = await _cuenta.ObtenerSaldoAsync(viaje.ConductorId, ct);
            planilla = PlanillaDesdeApp.Crear(lectura.Data, viaje, placa, conductor.NombreCompleto, saldoAnterior, _reglas.MaximoRenglonesGasto, Ahora);
            _db.Planillas.Add(planilla);
            await _db.SaveChangesAsync(ct);
            return true;
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            await tx.RollbackToSavepointAsync("planilla", CancellationToken.None);
            if (planilla is not null)
            {
                foreach (var gasto in planilla.Gastos) _db.Entry(gasto).State = EntityState.Detached;
                _db.Entry(planilla).State = EntityState.Detached;
            }
            _log.LogWarning(ex, "No se pudo leer la planilla del viaje {ViajeId} enviada desde la app.", viaje.Id);
            _auditoria.Registrar(AccionesAuditoria.PlanillaAppSinLectura, false, null, "Viaje", viaje.Id.ToString(),
                new { motivo = ex.GetType().Name });
            return false;
        }
    }

    // ------------------------------------------------------------------ Soportes

    private Task RechazarSoporteAsync(ElementoSp e, string motivo, CancellationToken ct, string estado = "Rechazado") =>
        AvisarAsync(ListaSitio.Soportes, e, new Dictionary<string, object?>
        {
            [CamposSp.EstadoSistema] = estado,
            [CamposSp.MotivoRechazo] = motivo,
        }, ct);

    private async Task ProcesarSoporteAsync(ElementoSp e, CancellationToken ct)
    {
        var existente = await _db.Soportes.Include(s => s.Archivos).FirstOrDefaultAsync(s => s.SpItemId == e.Id, ct);
        if (existente is not null)
        {
            await RevisarEdicionAsync(existente, e, ct);
            return;
        }

        // La app crea el soporte con Listo = No, sube las fotos y en un segundo guardado lo pone en Sí.
        // Mientras siga en No no se rechaza ni se le escribe nada: se procesa cuando cambie a Sí.
        if (!MapeoSharePoint.ASoporte(e).Listo) return;

        var conductor = await ConductorAsync(e.CreadoPor, ct);
        if (conductor is null)
        {
            await RechazarSoporteAsync(e, MensajeSinVinculo, ct, estado: "SinVincular");
            return;
        }

        var sp = MapeoSharePoint.ASoporte(e);
        if (sp.ViajeId is not { } viajeSp)
        {
            await RechazarSoporteAsync(e, "Elige el viaje al que pertenece el soporte.", ct);
            return;
        }
        var viaje = await _db.Viajes.AsNoTracking().FirstOrDefaultAsync(v => v.SpItemId == viajeSp, ct);
        if (viaje is null)
        {
            await RechazarSoporteAsync(e, "El viaje de este soporte no está registrado. Revisa el mensaje del viaje y vuelve a guardar el soporte.", ct);
            return;
        }
        if (viaje.ConductorId != conductor.Id)
        {
            // El rechazo escribe en el elemento y lo devuelve en el siguiente delta: se audita una sola vez por elemento.
            var yaAuditado = await _db.Auditoria.AsNoTracking().AnyAsync(a =>
                a.Accion == AccionesAuditoria.SoporteSospechoso
                && EF.Functions.JsonContains(a.Detalle!, JsonSerializer.Serialize(new { spItemId = e.Id })), ct);
            if (!yaAuditado)
                await _auditoria.RegistrarAparteAsync(AccionesAuditoria.SoporteSospechoso, false, null, "Viaje", viaje.Id.ToString(),
                    new { spItemId = e.Id, conductorId = conductor.Id, duenoViajeId = viaje.ConductorId, motivo = "El soporte apunta al viaje de otro conductor." }, ct);
            await RechazarSoporteAsync(e, "Este viaje no es tuyo.", ct);
            return;
        }
        if (viaje.Estado is EstadoViaje.Aprobado or EstadoViaje.Saldado)
        {
            // A15: además del rechazo, la administración ve la alerta en el viaje (una por elemento).
            if (viaje.ModoLiquidacion == ModoLiquidacion.Soportes)
                await _alertas.RegistrarEventoAsync(viaje.Id, MotorAlertas.SoporteTardio(e.Id, sp.ValorConductor), ct);
            await RechazarSoporteAsync(e, "El viaje ya fue aprobado y no recibe más soportes.", ct);
            return;
        }
        if (sp.Tipo is null || !Enum.GetNames<TipoSoporte>().Contains(sp.Tipo))
        {
            await RechazarSoporteAsync(e, "Elige un tipo de soporte válido.", ct);
            return;
        }
        if (sp.ValorConductor is not { } valor || valor < 0 || valor > _reglas.TopeValorMonetario)
        {
            await RechazarSoporteAsync(e, $"El valor debe estar entre 0 y {_reglas.TopeValorMonetario:N0}.", ct);
            return;
        }

        var adjuntos = await AdjuntosAsync(ListaSitio.Soportes, e.Id, ct);
        if (adjuntos.Count == 0)
        {
            await RechazarSoporteAsync(e, "Adjunta la foto del soporte.", ct, estado: "Pendiente");
            return;
        }
        if (TieneNombresRepetidos(adjuntos))
        {
            await RechazarSoporteAsync(e, MensajeNombresRepetidos, ct);
            return;
        }
        var guardados = new List<(string Nombre, Interfaces.ArchivoAlmacenado Archivo)>();
        foreach (var adjunto in adjuntos)
        {
            if (await GuardarAdjuntoAsync(ListaSitio.Soportes, e.Id, adjunto.Nombre, conductor.Codigo, viaje.Id, ct) is { } g) guardados.Add(g);
        }
        if (guardados.Count == 0)
        {
            await RechazarSoporteAsync(e, _hayImagenDemasiadoGrande ? MensajeImagenDemasiadoGrande
                : "La foto no es válida. Usa JPG, PNG, HEIC o PDF de hasta 15 MB.", ct);
            return;
        }

        var soporte = new Soporte
        {
            ViajeId = viaje.Id,
            SpItemId = e.Id,
            Tipo = Enum.Parse<TipoSoporte>(sp.Tipo),
            ValorConductor = CalculadoraLiquidacion.Redondear(valor),
            CategoriaConductor = PlanillaDesdeApp.Recortar(sp.Categoria, 60),
            Nota = PlanillaDesdeApp.Recortar(sp.Nota, 500),
            NombreVendedor = PlanillaDesdeApp.Recortar(sp.NombreVendedor, 150),
            DocumentoVendedor = PlanillaDesdeApp.Recortar(sp.DocumentoVendedor, 30),
            CelularVendedor = PlanillaDesdeApp.Recortar(sp.CelularVendedor, 20),
            CapturadoEn = sp.CapturadoEn?.UtcDateTime,
            RecibidoEn = Ahora,
            Estado = EstadoSoporte.Recibido,
            SnapshotOriginal = SnapshotSoporte.Crear(e.Campos, guardados.Select(g => new AdjuntoRecibido(g.Nombre, g.Archivo.Sha256))),
            HuellaApp = SnapshotSoporte.Huella(e.Campos, adjuntos.Select(a => a.Nombre)),
            UltimaModificacionVista = e.ModificadoEn?.UtcDateTime,
        };
        foreach (var (nombre, archivo) in guardados.DistinctBy(g => g.Archivo.Sha256))
        {
            soporte.Archivos.Add(NuevoArchivo(nombre, archivo));
        }
        _db.Soportes.Add(soporte);
        await _db.SaveChangesAsync(ct);

        Encolar(conductor.Id, "SoporteRecibido");
        _auditoria.Registrar(AccionesAuditoria.SoporteRecibido, true, null, "Soporte", soporte.Id.ToString(),
            new { spItemId = e.Id, soporte.ViajeId, tipo = soporte.Tipo.ToString(), soporte.ValorConductor, archivos = soporte.Archivos.Count });
    }

    /// <summary>
    /// Un soporte ya recibido volvió a aparecer en el delta. Si la huella de los campos de la app no
    /// cambió y el último cambio lo hizo la aplicación, se consulta el historial de versiones: si no
    /// hay ninguna versión de un usuario posterior a la última procesada, es una escritura del propio
    /// backend y se ignora. Si la hay (por ejemplo, el conductor reemplazó una foto por otra con el
    /// mismo nombre y luego escribió el backend), o si la huella cambió, se compara con el snapshot
    /// (campos y SHA-256 de los adjuntos): si difiere se marca EditadoDespuesDeEnviar, los archivos
    /// nuevos se agregan sin borrar los originales y se audita el antes y el después. El snapshot
    /// nunca se toca.
    /// </summary>
    private async Task RevisarEdicionAsync(Soporte soporte, ElementoSp e, CancellationToken ct)
    {
        var adjuntos = await AdjuntosAsync(ListaSitio.Soportes, e.Id, ct);
        var huella = SnapshotSoporte.Huella(e.Campos, adjuntos.Select(a => a.Nombre));
        var vistaAnterior = soporte.UltimaModificacionVista;
        soporte.UltimaModificacionVista = e.ModificadoEn?.UtcDateTime ?? vistaAnterior;

        if (!await EdicionPorRevisarAsync(soporte.HuellaApp, vistaAnterior, e, adjuntos, ct)) return;
        if (TieneNombresRepetidos(adjuntos))
        {
            // Ya está recibido: no se reescribe su estado en SharePoint; queda como error auditado.
            throw new InvalidOperationException("El soporte tiene adjuntos con nombre repetido; no se puede comparar con el snapshot.");
        }

        var codigo = await _db.Viajes.Where(v => v.Id == soporte.ViajeId).Select(v => v.Conductor!.Codigo).FirstAsync(ct);
        var actuales = new HashSet<string>(StringComparer.Ordinal);
        var nuevos = new List<(string Nombre, Interfaces.ArchivoAlmacenado Archivo)>();
        foreach (var adjunto in adjuntos)
        {
            if (await GuardarAdjuntoAsync(ListaSitio.Soportes, e.Id, adjunto.Nombre, codigo, soporte.ViajeId, ct) is not { } g) continue;
            actuales.Add(g.Archivo.Sha256);
            if (soporte.Archivos.All(a => a.Sha256 != g.Archivo.Sha256) && nuevos.All(n => n.Archivo.Sha256 != g.Archivo.Sha256)) nuevos.Add(g);
        }

        var camposCambiados = SnapshotSoporte.CamposCambiados(soporte.SnapshotOriginal, e.Campos);
        var originales = SnapshotSoporte.HashesOriginales(soporte.SnapshotOriginal);
        var difiereDelSnapshot = camposCambiados.Count > 0 || !actuales.SetEquals(originales);
        var cambioNuevo = huella != soporte.HuellaApp || nuevos.Count > 0;

        soporte.HuellaApp = huella;
        foreach (var (nombre, archivo) in nuevos)
        {
            soporte.Archivos.Add(NuevoArchivo(nombre, archivo, soporteId: soporte.Id));
        }

        if (difiereDelSnapshot && cambioNuevo)
        {
            soporte.EditadoDespuesDeEnviar = true;
            // Con el conductor y el viaje ya tomados (orden único): si el viaje está aprobado o saldado,
            // los archivos nuevos quedan como evidencia, sin tocar valores ni saldo, con A15 y el aviso
            // al conductor (lo escribe la publicación en MotivoRechazo).
            var viaje = await _db.Viajes.AsNoTracking().Where(v => v.Id == soporte.ViajeId)
                .Select(v => new { v.Estado, v.ModoLiquidacion, v.ConductorId }).FirstAsync(ct);
            var trasAprobacion = viaje.Estado is EstadoViaje.Aprobado or EstadoViaje.Saldado;
            if (trasAprobacion)
            {
                soporte.EditadoTrasAprobacion = true;
                if (viaje.ModoLiquidacion == ModoLiquidacion.Soportes)
                    await _alertas.RegistrarEventoAsync(soporte.ViajeId, MotorAlertas.SoporteEditadoTrasAprobacion(e.Id, soporte.Id, huella), ct);
                Encolar(viaje.ConductorId, "SoporteEditadoTrasAprobacion");
            }
            using var snapshot = JsonDocument.Parse(soporte.SnapshotOriginal);
            _auditoria.Registrar(AccionesAuditoria.SoporteEditadoDespuesDeEnviar, false, null, "Soporte", soporte.Id.ToString(),
                new
                {
                    spItemId = e.Id,
                    camposCambiados,
                    antes = snapshot.RootElement.GetProperty("campos").Clone(),
                    despues = SnapshotSoporte.CamposDeApp(e.Campos),
                    adjuntosOriginales = originales.Order(StringComparer.Ordinal),
                    adjuntosActuales = actuales.Order(StringComparer.Ordinal),
                    archivosNuevos = nuevos.Select(n => n.Archivo.Sha256),
                    trasAprobacion,
                });
        }
    }

    /// <summary>
    /// ¿Hay algo que comparar con el snapshot? No, si la huella de los campos de la app no cambió, el
    /// último cambio lo hizo la aplicación y no hay versiones de un usuario posteriores a la última vista.
    /// </summary>
    private async Task<bool> EdicionPorRevisarAsync(string? huellaGuardada, DateTime? vistaAnterior, ElementoSp e,
        IReadOnlyList<AdjuntoSp> adjuntos, CancellationToken ct) =>
        SnapshotSoporte.Huella(e.Campos, adjuntos.Select(a => a.Nombre)) != huellaGuardada || e.ModificadoPor is not null
        || await EditadoPorUsuarioDesdeAsync(e.Id, vistaAnterior, ct);

    /// <summary>¿Hay alguna versión hecha por un usuario después de la última modificación procesada?</summary>
    private async Task<bool> EditadoPorUsuarioDesdeAsync(int spItemId, DateTime? vistaAnterior, CancellationToken ct)
    {
        var versiones = await VersionesAsync(ListaSitio.Soportes, spItemId, ct);
        return versiones.Any(v => v.ModificadoPor is not null
            && (vistaAnterior is null || v.ModificadoEn is null || v.ModificadoEn.Value.UtcDateTime > vistaAnterior.Value));
    }

    // ------------------------------------------------------------------ Reportes

    private async Task ProcesarReporteAsync(ElementoSp e, CancellationToken ct)
    {
        if (await _db.ReportesConductor.AnyAsync(r => r.SpItemId == e.Id, ct)) return;

        var conductor = await ConductorAsync(e.CreadoPor, ct);
        if (conductor is null)
        {
            await AvisarAsync(ListaSitio.Reportes, e, new Dictionary<string, object?>
            {
                [CamposSp.EstadoSistema] = "SinVincular",
                [CamposSp.Respuesta] = MensajeSinVinculo,
            }, ct);
            return;
        }

        var sp = MapeoSharePoint.AReporte(e);
        var tipo = sp.Tipo is not null && Enum.GetNames<TipoReporteConductor>().Contains(sp.Tipo)
            ? Enum.Parse<TipoReporteConductor>(sp.Tipo)
            : TipoReporteConductor.Otro;
        // Solo se vincula a un viaje del mismo conductor.
        int? viajeId = sp.ViajeId is { } v
            ? await _db.Viajes.Where(x => x.SpItemId == v && x.ConductorId == conductor.Id).Select(x => (int?)x.Id).FirstOrDefaultAsync(ct)
            : null;

        var reporte = new ReporteConductor
        {
            ConductorId = conductor.Id,
            ViajeId = viajeId,
            SpItemId = e.Id,
            Tipo = tipo,
            Valor = sp.Valor is { } valor && valor >= 0 && valor <= _reglas.TopeValorMonetario ? CalculadoraLiquidacion.Redondear(valor) : null,
            Fecha = sp.Fecha,
            Nota = PlanillaDesdeApp.Recortar(sp.Nota, 500),
            Estado = EstadoReporteConductor.Pendiente,
            CreadoEn = Ahora,
        };
        _db.ReportesConductor.Add(reporte);
        await _db.SaveChangesAsync(ct);

        Encolar(conductor.Id, "ReporteRecibido");
        _auditoria.Registrar(AccionesAuditoria.ReporteConductorRecibido, true, null, "ReporteConductor", reporte.Id.ToString(),
            new { spItemId = e.Id, tipo = tipo.ToString(), reporte.ViajeId, reporte.Valor });
    }
}
