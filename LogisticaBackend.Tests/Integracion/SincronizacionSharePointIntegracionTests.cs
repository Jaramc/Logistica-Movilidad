using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Services;
using LogisticaBackend.SharePoint;
using LogisticaBackend.SharePoint.Sincronizacion;
using LogisticaBackend.Tests.Integracion.Infraestructura;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;

namespace LogisticaBackend.Tests.Integracion;

using Soporte = LogisticaBackend.Domain.Entities.Soporte;

/// <summary>
/// Bloque 5 de la fase 2: ingesta desde el sitio Viajes con el falso de SharePoint y PostgreSQL
/// real. Cada prueba crea sus propios conductores y placas; el falso y la base se comparten.
/// </summary>
[Collection(ColeccionIntegracion.Nombre)]
public class SincronizacionSharePointIntegracionTests
{
    private readonly FabricaApi _fabrica;
    private readonly SitioViajesFalso _sitio;

    public SincronizacionSharePointIntegracionTests(PostgresFixture postgres)
    {
        _fabrica = Fabricas.SharePoint(postgres);
        _sitio = _fabrica.Services.GetRequiredService<SitioViajesFalso>();
    }

    // ------------------------------------------------------------------ auxiliares

    private sealed record ConductorSp(int Id, string Codigo, Guid Oid);

    private Task<ResultadoSincronizacion> CicloAsync() =>
        Sembrador.EnScopeAsync(_fabrica, sp => sp.GetRequiredService<SincronizadorSharePoint>().EjecutarCicloAsync());

    private Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> consulta) =>
        Sembrador.EnScopeAsync(_fabrica, sp => consulta(sp.GetRequiredService<AppDbContext>()));

    private async Task<ConductorSp> ConductorAsync(bool vinculado = true)
    {
        var oid = Guid.NewGuid();
        var codigo = $"S{Random.Shared.Next(1_000_000, 9_999_999)}";
        var id = await DbAsync(async db =>
        {
            var c = new Conductor
            {
                Codigo = codigo, NombreCompleto = "CONDUCTOR SINCRONIZACION", Cedula = Random.Shared.Next(100_000_000, 999_999_999).ToString(),
                EntraObjectId = vinculado ? oid : null, CuentaMicrosoft = vinculado ? "conductor1@ejemplo.com" : null,
            };
            db.Conductores.Add(c);
            await db.SaveChangesAsync();
            return c.Id;
        });
        return new ConductorSp(id, codigo, oid);
    }

    /// <summary>Vehículo en la base y su placa en la lista Placas del falso. Devuelve el id del elemento de Placas.</summary>
    private async Task<(int VehiculoId, int PlacaItem, string Placa)> PlacaAsync(bool activa = true)
    {
        var letras = string.Concat(Enumerable.Range(0, 3).Select(_ => (char)('A' + Random.Shared.Next(26))));
        var placa = $"{letras}{Random.Shared.Next(0, 1000):000}";
        var vehiculoId = await DbAsync(async db =>
        {
            var v = new Vehiculo { Placa = placa, Activo = activa };
            db.Vehiculos.Add(v);
            await db.SaveChangesAsync();
            return v.Id;
        });
        return (vehiculoId, await _sitio.CrearPlacaAsync(placa), placa);
    }

    private static Dictionary<string, object?> CamposViaje(int placaItem, string? estadoApp = null) => new()
    {
        [CamposSp.PlacaLookupId] = placaItem,
        [CamposSp.Origen] = "BOGOTA",
        [CamposSp.Destino] = "MEDELLIN",
        [CamposSp.Cliente] = "CLIENTE UNO",
        [CamposSp.Manifiesto] = "MAN-001",
        [CamposSp.Flete] = 1_500_000,
        [CamposSp.AnticipoDeclarado] = 500_000,
        [CamposSp.FechaInicio] = "2026-11-01T05:00:00Z",
        [CamposSp.EstadoApp] = estadoApp ?? CamposSp.EstadoAppAbierto,
    };

    private static Dictionary<string, object?> CamposSoporte(int viajeItem, decimal valor = 18_700m, string tipo = "TiquetePeaje") => new()
    {
        [CamposSp.ViajeLookupId] = viajeItem,
        [CamposSp.Tipo] = tipo,
        [CamposSp.ValorConductor] = valor,
        [CamposSp.Categoria] = "PEAJES",
        [CamposSp.Nota] = "Peaje",
        [CamposSp.CapturadoEn] = "2026-11-02T13:45:10Z",
        [CamposSp.Listo] = true,
    };

    private static byte[] Jpeg()
    {
        var bytes = new byte[64];
        Random.Shared.NextBytes(bytes);
        bytes[0] = 0xFF; bytes[1] = 0xD8; bytes[2] = 0xFF;
        return bytes;
    }

    /// <summary>Conductor vinculado con un viaje abierto ya ingresado. Devuelve el id del elemento y el id del viaje.</summary>
    private async Task<(ConductorSp Conductor, int ViajeItem, int ViajeId)> ViajeAbiertoAsync()
    {
        var conductor = await ConductorAsync();
        var (_, placaItem, _) = await PlacaAsync();
        var item = _sitio.CrearComo(conductor.Oid, ListaSitio.Viajes, CamposViaje(placaItem));
        await CicloAsync();
        var viajeId = await DbAsync(db => db.Viajes.Where(v => v.SpItemId == item).Select(v => v.Id).SingleAsync());
        return (conductor, item, viajeId);
    }

    private int EscriturasEn(ListaSitio lista, int id) => _sitio.Escrituras.Count(x => x.Lista == lista && x.Id == id);

    private Task<int> AuditoriasAsync(string accion, string entidadId) =>
        DbAsync(db => db.Auditoria.CountAsync(a => a.Accion == accion && a.EntidadId == entidadId));

    // ------------------------------------------------------------------ Perfiles

    [Fact]
    public async Task Perfil_SeVinculaEncolaYValeElMasAntiguo()
    {
        var c = await ConductorAsync();
        var primero = _sitio.CrearComo(c.Oid, ListaSitio.Perfiles, new Dictionary<string, object?>());
        var segundo = _sitio.CrearComo(c.Oid, ListaSitio.Perfiles, new Dictionary<string, object?>());

        await CicloAsync();

        (await DbAsync(db => db.PerfilesSharePoint.Where(p => p.ConductorId == c.Id).Select(p => p.SpItemId).SingleAsync())).ShouldBe(primero);
        segundo.ShouldBeGreaterThan(primero);
        // Se encola una vez y el bloque 7 la publica al final del mismo ciclo, en el perfil más antiguo.
        var publicaciones = await DbAsync(db => db.PublicacionesPendientes.Where(p => p.ConductorId == c.Id).ToListAsync());
        publicaciones.ShouldHaveSingleItem().PublicadoEn.ShouldNotBeNull();
        _sitio.Campos(ListaSitio.Perfiles, primero)[CamposSp.SaldoTexto].ShouldBe("Estás a paz y salvo");
        _sitio.Campos(ListaSitio.Perfiles, segundo).ShouldNotContainKey(CamposSp.SaldoTexto);
    }

    // ------------------------------------------------------------------ Viajes

    [Fact]
    public async Task Viaje_SinVinculo_NoCreaNadaYAvisaUnaSolaVez()
    {
        var (_, placaItem, _) = await PlacaAsync();
        var desconocido = Guid.NewGuid();
        var item = _sitio.CrearComo(desconocido, ListaSitio.Viajes, CamposViaje(placaItem));

        await CicloAsync();
        await CicloAsync(); // su propia escritura vuelve en el delta: no debe escribir otra vez

        (await DbAsync(db => db.Viajes.AnyAsync(v => v.SpItemId == item))).ShouldBeFalse();
        _sitio.Campos(ListaSitio.Viajes, item)[CamposSp.MensajeSistema].ShouldBe(SincronizadorSharePoint.MensajeSinVinculo);
        EscriturasEn(ListaSitio.Viajes, item).ShouldBe(1);
    }

    [Fact]
    public async Task Viaje_Nuevo_SeCreaConLosCamposDeLaAppYEncolaPublicacion()
    {
        var c = await ConductorAsync();
        var (vehiculoId, placaItem, _) = await PlacaAsync();
        var item = _sitio.CrearComo(c.Oid, ListaSitio.Viajes, CamposViaje(placaItem));

        await CicloAsync();
        await CicloAsync(); // idempotente

        var viaje = await DbAsync(db => db.Viajes.AsNoTracking().SingleAsync(v => v.SpItemId == item));
        viaje.ConductorId.ShouldBe(c.Id);
        viaje.VehiculoId.ShouldBe(vehiculoId);
        viaje.Estado.ShouldBe(EstadoViaje.Abierto);
        viaje.ModoLiquidacion.ShouldBe(ModoLiquidacion.Soportes); // fase 3: los viajes de la app se liquidan con los soportes
        viaje.Origen.ShouldBe("BOGOTA");
        viaje.Cliente.ShouldBe("CLIENTE UNO");
        viaje.Manifiesto.ShouldBe("MAN-001");
        viaje.Flete.ShouldBe(1_500_000m);
        viaje.AnticipoDeclarado.ShouldBe(500_000m);
        viaje.FechaInicio.ShouldBe(new DateOnly(2026, 11, 1));
        viaje.CreadoPorUsuarioId.ShouldBeNull();
        (await DbAsync(db => db.PublicacionesPendientes.CountAsync(p => p.ConductorId == c.Id))).ShouldBe(1);
        (await AuditoriasAsync(AccionesAuditoria.ViajeAbiertoDesdeApp, viaje.Id.ToString())).ShouldBe(1);
        // Bloque 7: al final del ciclo se publica lo que el conductor debe ver.
        _sitio.Campos(ListaSitio.Viajes, item)[CamposSp.IdSistema].ShouldBe((decimal)viaje.Id);
        _sitio.Campos(ListaSitio.Viajes, item)[CamposSp.EstadoSistema].ShouldBe("Abierto");
    }

    [Fact]
    public async Task Viaje_PlacaInactivaOInexistente_Avisa()
    {
        var c = await ConductorAsync();
        var (_, placaInactiva, _) = await PlacaAsync(activa: false);
        var conInactiva = _sitio.CrearComo(c.Oid, ListaSitio.Viajes, CamposViaje(placaInactiva));
        var sinPlaca = _sitio.CrearComo(c.Oid, ListaSitio.Viajes, CamposViaje(999_999));

        await CicloAsync();

        (await DbAsync(db => db.Viajes.AnyAsync(v => v.ConductorId == c.Id))).ShouldBeFalse();
        _sitio.Campos(ListaSitio.Viajes, conInactiva)[CamposSp.MensajeSistema].ShouldBe("La placa elegida no existe o no está activa.");
        _sitio.Campos(ListaSitio.Viajes, sinPlaca)[CamposSp.MensajeSistema].ShouldBe("La placa elegida no existe o no está activa.");
    }

    [Fact]
    public async Task Viaje_SegundoAbiertoDelConductorOdeLaPlaca_Avisa()
    {
        var (c, _, _) = await ViajeAbiertoAsync();
        var (_, otraPlaca, _) = await PlacaAsync();
        var segundo = _sitio.CrearComo(c.Oid, ListaSitio.Viajes, CamposViaje(otraPlaca));

        var otro = await ConductorAsync();
        var (_, placaOcupada, _) = await PlacaAsync();
        _sitio.CrearComo(otro.Oid, ListaSitio.Viajes, CamposViaje(placaOcupada));
        await CicloAsync();
        var c3 = await ConductorAsync();
        var mismaPlaca = _sitio.CrearComo(c3.Oid, ListaSitio.Viajes, CamposViaje(placaOcupada));

        await CicloAsync();

        (await DbAsync(db => db.Viajes.CountAsync(v => v.ConductorId == c.Id))).ShouldBe(1);
        _sitio.Campos(ListaSitio.Viajes, segundo)[CamposSp.MensajeSistema].ShouldBe("Ya tienes un viaje abierto o en revisión. Debe cerrarse antes de abrir otro.");
        ((string)_sitio.Campos(ListaSitio.Viajes, mismaPlaca)[CamposSp.MensajeSistema]!).ShouldContain("ya tiene un viaje abierto o en revisión");
        (await DbAsync(db => db.Viajes.AnyAsync(v => v.ConductorId == c3.Id))).ShouldBeFalse();
    }

    [Fact]
    public async Task Viaje_LaOficinaYaLoAbrio_AvisaConElMensajeClaro_YElPerfilLoMuestra()
    {
        var c = await ConductorAsync();
        var perfilItem = _sitio.CrearComo(c.Oid, ListaSitio.Perfiles, new Dictionary<string, object?>());
        var (vehiculoOficina, _, placaOficina) = await PlacaAsync();
        // El viaje que abrió la oficina desde el panel (sin elemento en SharePoint).
        await DbAsync(async db =>
        {
            db.Viajes.Add(new Viaje
            {
                ConductorId = c.Id, VehiculoId = vehiculoOficina, Origen = "MEDELLIN", Destino = "BOGOTA", Cliente = "CLIENTE INVENTADO",
                Flete = 2_000_000m, FechaInicio = new DateOnly(2026, 11, 1), Estado = EstadoViaje.Abierto,
                ModoLiquidacion = ModoLiquidacion.Soportes, CanalCreacion = CanalCreacionViaje.Panel,
            });
            Outbox.Encolar(db, c.Id, "ViajeAbierto", DateTime.UtcNow);
            return await db.SaveChangesAsync();
        });
        var (_, otraPlaca, _) = await PlacaAsync();
        var desdeLaApp = _sitio.CrearComo(c.Oid, ListaSitio.Viajes, CamposViaje(otraPlaca));

        await CicloAsync();

        (await DbAsync(db => db.Viajes.CountAsync(v => v.ConductorId == c.Id))).ShouldBe(1);
        _sitio.Campos(ListaSitio.Viajes, desdeLaApp)[CamposSp.MensajeSistema]
            .ShouldBe($"La oficina ya tiene abierto tu viaje {placaOficina} MEDELLIN → BOGOTA. Envía tus soportes a la oficina o pide que lo cierren.");
        // El outbox no queda atascado: se publicó el perfil del conductor, con el viaje de la oficina.
        (await DbAsync(db => db.PublicacionesPendientes.CountAsync(p => p.ConductorId == c.Id && p.PublicadoEn == null))).ShouldBe(0);
        ((string)_sitio.Campos(ListaSitio.Perfiles, perfilItem)[CamposSp.UltimosMovimientos]!)
            .ShouldContain($"Viaje {placaOficina} MEDELLIN → BOGOTA abierto por la oficina");

        // El siguiente ciclo no vuelve a tocar el elemento ni deja nada pendiente.
        await CicloAsync();
        (await DbAsync(db => db.PublicacionesPendientes.CountAsync(p => p.ConductorId == c.Id && p.PublicadoEn == null))).ShouldBe(0);
        (await DbAsync(db => db.Viajes.CountAsync(v => v.ConductorId == c.Id))).ShouldBe(1);
    }

    [Fact]
    public async Task Viaje_CamposInvalidos_AvisaConLasReglasDelPanel()
    {
        var c = await ConductorAsync();
        var (_, placaItem, _) = await PlacaAsync();
        var campos = CamposViaje(placaItem);
        campos[CamposSp.Origen] = "";
        campos[CamposSp.FechaInicio] = "2030-01-01T05:00:00Z";
        var item = _sitio.CrearComo(c.Oid, ListaSitio.Viajes, campos);

        await CicloAsync();

        var mensaje = (string)_sitio.Campos(ListaSitio.Viajes, item)[CamposSp.MensajeSistema]!;
        mensaje.ShouldContain("El origen es obligatorio");
        mensaje.ShouldContain("La fecha de inicio no puede ser futura");
        (await DbAsync(db => db.Viajes.AnyAsync(v => v.SpItemId == item))).ShouldBeFalse();
    }

    [Fact]
    public async Task Viaje_BorradorDeLaAppConFechasImposibles_SeGuardaAvisaYNoSeApruebaHastaCorregirla()
    {
        // H04: el OCR leyó junio en un viaje que empezó en noviembre. El borrador se guarda (no se pierde
        // la foto), el detalle del viaje avisa qué corregir, guardar con esas fechas da 422 y aprobar
        // nunca da 500. Corregida, solo queda la advertencia por la fecha de la app (no bloquea).
        var (_, item, viajeId) = await ViajeAbiertoAsync();
        _sitio.Adjuntar(ListaSitio.Viajes, item, "planilla.jpg", Jpeg());
        _sitio.EditarComo(ListaSitio.Viajes, item, new Dictionary<string, object?>
        {
            [CamposSp.EstadoApp] = CamposSp.EstadoAppEnviadoARevision,
            [CamposSp.FechaFin] = "2026-11-04T05:00:00Z",
        });
        _fabrica.Ocr.Fechas = (new DateOnly(2026, 6, 13), new DateOnly(2026, 6, 19));
        try
        {
            await CicloAsync();
        }
        finally
        {
            _fabrica.Ocr.Fechas = null;
        }

        var borrador = await DbAsync(db => db.Planillas.AsNoTracking().SingleAsync(p => p.ViajeId == viajeId));
        borrador.EstadoRevision.ShouldBe(EstadoRevision.Pendiente);
        borrador.FechaFinal.ShouldBe(new DateOnly(2026, 6, 19));
        (await DbAsync(db => db.SoporteArchivos.CountAsync(a => a.ViajeId == viajeId))).ShouldBe(1);

        var (revisor, _) = await Sembrador.SesionAsync(_fabrica, LogisticaBackend.Auth.Roles.Revisor);
        using (revisor)
        {
            var detalle = await (await revisor.GetAsync($"/api/viajes/{viajeId}")).JsonAsync();
            var avisos = detalle.GetProperty("avisosPlanilla").EnumerateArray().Select(a => a.GetString()).ToList();
            avisos.ShouldContain("La fecha final de la planilla (19/06/2026) es anterior al inicio del viaje (01/11/2026). Corrígela antes de aprobar.");
            avisos.ShouldContain("El conductor puso en la app que el viaje terminó el 04/11/2026, pero la planilla dice 19/06/2026. " +
                "El viaje se cierra con la fecha de la planilla.");

            (await revisor.PostAsync($"/api/viajes/{viajeId}/traslados",
                new { fecha = "2026-11-02", valor = 500_000m, medio = "Transferencia", nota = (string?)null })).StatusCode
                .ShouldBe(System.Net.HttpStatusCode.Created);
            (await revisor.PostAsync($"/api/viajes/{viajeId}/aprobar")).StatusCode.ShouldBe(System.Net.HttpStatusCode.UnprocessableEntity);

            object Planilla(string inicial, string final) => new
            {
                viajeId, origen = "BOGOTA", destino = "MEDELLIN", fechaInicial = inicial, fechaFinal = final, flete = 1_500_000m, anticipo = 500_000m,
                gastos = new[] { new { concepto = "PEAJES", valor = 45_000m } },
            };
            var conJunio = await revisor.PostAsync("/api/planillas", Planilla("2026-06-13", "2026-06-19"));
            conJunio.StatusCode.ShouldBe(System.Net.HttpStatusCode.UnprocessableEntity);
            (await conJunio.JsonAsync()).GetProperty("detail").GetString()
                .ShouldBe("La fecha final de la planilla (19/06/2026) es anterior al inicio del viaje (01/11/2026). Corrígela antes de guardar.");

            // Corregida: 08/11 difiere en más de un día de la fecha de la app (04/11). Advierte, no bloquea.
            var corregida = await revisor.PostAsync("/api/planillas", Planilla("2026-11-01", "2026-11-08"));
            corregida.StatusCode.ShouldBe(System.Net.HttpStatusCode.Created, await corregida.Content.ReadAsStringAsync());
            (await corregida.JsonAsync()).GetProperty("advertencias").EnumerateArray().Select(a => a.GetString())
                .ShouldContain("El conductor puso en la app que el viaje terminó el 04/11/2026, pero la planilla dice 08/11/2026. " +
                    "El viaje se cierra con la fecha de la planilla.");

            // Aprobarlo (viaje por soportes) exige decidir sus alertas; el cierre con la fecha de la
            // planilla lo prueba PlanillasIntegracionTests.Aprobar_CierraElViajeConLaFechaFinalDeLaPlanillaRevisada.
            var detalleCorregido = await (await revisor.GetAsync($"/api/viajes/{viajeId}")).JsonAsync();
            detalleCorregido.GetProperty("avisosPlanilla").EnumerateArray().Select(a => a.GetString()).ShouldBe(
                ["El conductor puso en la app que el viaje terminó el 04/11/2026, pero la planilla dice 08/11/2026. " +
                    "El viaje se cierra con la fecha de la planilla."]);
        }
    }

    [Fact]
    public async Task Viaje_EnviadoARevisionConPlanilla_GuardaFotoCreaBorradorYPasaAEnRevision()
    {
        var (c, item, viajeId) = await ViajeAbiertoAsync();
        var foto = Jpeg();
        _sitio.Adjuntar(ListaSitio.Viajes, item, "planilla.jpg", foto);
        _sitio.EditarComo(ListaSitio.Viajes, item, new Dictionary<string, object?>
        {
            [CamposSp.EstadoApp] = CamposSp.EstadoAppEnviadoARevision,
            [CamposSp.FechaFin] = "2026-11-04T05:00:00Z",
        });

        await CicloAsync();
        await CicloAsync(); // idempotente

        var viaje = await DbAsync(db => db.Viajes.AsNoTracking().Include(v => v.Planilla).ThenInclude(p => p!.Gastos).SingleAsync(v => v.Id == viajeId));
        viaje.Estado.ShouldBe(EstadoViaje.EnRevision);
        viaje.FechaFin.ShouldBe(new DateOnly(2026, 11, 4));
        viaje.Planilla.ShouldNotBeNull();
        viaje.Planilla.EstadoRevision.ShouldBe(EstadoRevision.Pendiente);
        viaje.Planilla.CreadoPorUsuarioId.ShouldBeNull();
        viaje.Planilla.Anticipo.ShouldBe(2_800_000m); // del OCR falso
        viaje.Planilla.Gastos.Count.ShouldBe(2);
        viaje.Planilla.Placa.ShouldNotBe("HCN640"); // la placa sale del viaje, no del OCR

        var archivo = await DbAsync(db => db.SoporteArchivos.AsNoTracking().SingleAsync(a => a.ViajeId == viajeId));
        archivo.SoporteId.ShouldBeNull();
        archivo.ContentType.ShouldBe("image/jpeg");
        archivo.RutaAlmacen.ShouldStartWith($"{c.Codigo}/{viajeId}/");
        (await AuditoriasAsync(AccionesAuditoria.ViajeEnviadoARevisionDesdeApp, viajeId.ToString())).ShouldBe(1);
    }

    [Fact]
    public async Task Viaje_AlAprobarseConPlanillaSinRevisar_Devuelve422_YTrasRevisarYGuardarSeAprueba()
    {
        var (_, item, viajeId) = await ViajeAbiertoAsync();
        _sitio.Adjuntar(ListaSitio.Viajes, item, "planilla.jpg", Jpeg());
        _sitio.EditarComo(ListaSitio.Viajes, item, new Dictionary<string, object?> { [CamposSp.EstadoApp] = CamposSp.EstadoAppEnviadoARevision });
        await CicloAsync();
        var planillaId = await DbAsync(db => db.Planillas.Where(p => p.ViajeId == viajeId).Select(p => p.Id).SingleAsync());

        var (revisor, usuario) = await Sembrador.SesionAsync(_fabrica, LogisticaBackend.Auth.Roles.Revisor);
        using (revisor)
        {
            var traslado = await revisor.PostAsync($"/api/viajes/{viajeId}/traslados",
                new { fecha = "2026-11-02", valor = 500_000m, medio = "Transferencia", nota = (string?)null });
            traslado.StatusCode.ShouldBe(System.Net.HttpStatusCode.Created, await traslado.Content.ReadAsStringAsync());

            // 1. Aprobar con el borrador sin revisar: 422 y nada cambia.
            var sinRevisar = await revisor.PostAsync($"/api/viajes/{viajeId}/aprobar");
            sinRevisar.StatusCode.ShouldBe(System.Net.HttpStatusCode.UnprocessableEntity);
            (await sinRevisar.JsonAsync()).GetProperty("detail").GetString().ShouldBe(CuentaConductorService.MensajePlanillaSinRevisar);
            (await DbAsync(db => db.Viajes.Where(v => v.Id == viajeId).Select(v => v.Estado).SingleAsync())).ShouldBe(EstadoViaje.EnRevision);
            (await DbAsync(db => db.MovimientosSaldo.AnyAsync(m => m.ViajeId == viajeId))).ShouldBeFalse();

            // 2. Revisar: el procesador carga el borrador.
            var cargado = await revisor.GetAsync($"/api/planillas/{planillaId}");
            cargado.StatusCode.ShouldBe(System.Net.HttpStatusCode.OK);
            var borrador = await cargado.JsonAsync();
            borrador.GetProperty("estadoRevision").GetString().ShouldBe("Pendiente");
            borrador.GetProperty("gastos").GetArrayLength().ShouldBe(2);

            // 3. Guardar lo corregido: reemplaza el borrador (mismo id) y queda aprobado.
            var guardar = await revisor.PostAsync("/api/planillas", new
            {
                viajeId, origen = "BOGOTA", destino = "MEDELLIN", fechaInicial = "2026-11-01", fechaFinal = "2026-11-04",
                flete = 1_500_000m, anticipo = 500_000m,
                gastos = new[]
                {
                    new { concepto = "Peaje Pescadero", valor = 45_000m },
                    new { concepto = "ACPM", valor = 1_158_300m },
                    new { concepto = "Parqueadero", valor = 20_000m },
                },
            });
            guardar.StatusCode.ShouldBe(System.Net.HttpStatusCode.Created, await guardar.Content.ReadAsStringAsync());

            var revisada = await DbAsync(db => db.Planillas.AsNoTracking().Include(p => p.Gastos).SingleAsync(p => p.ViajeId == viajeId));
            revisada.Id.ShouldBe(planillaId);
            revisada.EstadoRevision.ShouldBe(EstadoRevision.Aprobado);
            revisada.RevisadoPorUsuarioId.ShouldBe(usuario.Id);
            revisada.CreadoPorUsuarioId.ShouldBeNull(); // la creó la sincronización
            revisada.Anticipo.ShouldBe(500_000m);       // corregido (el OCR leyó 2.800.000)
            revisada.Gastos.Count.ShouldBe(3);
            revisada.TotalGastos.ShouldBe(1_223_300m);

            // Ya revisada, no se puede volver a guardar encima.
            var otraVez = await revisor.PostAsync("/api/planillas", new
            {
                viajeId, origen = "X", destino = "Y", fechaInicial = "2026-11-01", fechaFinal = "2026-11-04",
                flete = 1m, anticipo = 0m, gastos = new[] { new { concepto = "A", valor = 1m } },
            });
            otraVez.StatusCode.ShouldBe(System.Net.HttpStatusCode.Conflict);

            // 4. Aprobar: ahora sí (fase 3: un Administrador decide antes sus alertas).
            var (admin, _) = await Sembrador.SesionAsync(_fabrica, LogisticaBackend.Auth.Roles.Administrador);
            using var _admin = admin;
            var aprobar = await AprobacionPruebas.AprobarAsync(admin, viajeId);
            aprobar.StatusCode.ShouldBe(System.Net.HttpStatusCode.OK, await aprobar.Content.ReadAsStringAsync());
        }

        (await DbAsync(db => db.Viajes.Where(v => v.Id == viajeId).Select(v => v.Estado).SingleAsync()))
            .ShouldBeOneOf(EstadoViaje.Aprobado, EstadoViaje.Saldado);
        (await DbAsync(db => db.MovimientosSaldo.CountAsync(m => m.ViajeId == viajeId))).ShouldBe(1);
    }

    [Fact]
    public async Task Viaje_FotoDeLaPlanillaConEstadoAbierto_NoSeEnviaARevisionHastaQueCambie()
    {
        var (_, item, viajeId) = await ViajeAbiertoAsync();
        _sitio.Adjuntar(ListaSitio.Viajes, item, "planilla.jpg", Jpeg());

        // La foto subió, pero la app aún no hizo el segundo guardado con EnviadoARevision.
        await CicloAsync();
        (await DbAsync(db => db.Viajes.Where(v => v.Id == viajeId).Select(v => v.Estado).SingleAsync())).ShouldBe(EstadoViaje.Abierto);
        (await DbAsync(db => db.Planillas.AnyAsync(p => p.ViajeId == viajeId))).ShouldBeFalse();
        (await DbAsync(db => db.SoporteArchivos.AnyAsync(a => a.ViajeId == viajeId))).ShouldBeFalse();

        _sitio.EditarComo(ListaSitio.Viajes, item, new Dictionary<string, object?> { [CamposSp.EstadoApp] = CamposSp.EstadoAppEnviadoARevision });
        await CicloAsync();
        (await DbAsync(db => db.Viajes.Where(v => v.Id == viajeId).Select(v => v.Estado).SingleAsync())).ShouldBe(EstadoViaje.EnRevision);
        (await DbAsync(db => db.Planillas.AnyAsync(p => p.ViajeId == viajeId))).ShouldBeTrue();
    }

    [Fact]
    public async Task Viaje_EnviadoARevisionSinAdjunto_AvisaYNoCambiaElEstado()
    {
        var (_, item, viajeId) = await ViajeAbiertoAsync();
        _sitio.EditarComo(ListaSitio.Viajes, item, new Dictionary<string, object?> { [CamposSp.EstadoApp] = CamposSp.EstadoAppEnviadoARevision });

        await CicloAsync();

        (await DbAsync(db => db.Viajes.Where(v => v.Id == viajeId).Select(v => v.Estado).SingleAsync())).ShouldBe(EstadoViaje.Abierto);
        _sitio.Campos(ListaSitio.Viajes, item)[CamposSp.MensajeSistema].ShouldBe("Adjunta la foto de la planilla para enviar el viaje a revisión.");
    }

    [Fact]
    public async Task Viaje_EnviadoARevisionConOcrCaido_PasaARevisionSinPlanilla()
    {
        var (_, item, viajeId) = await ViajeAbiertoAsync();
        _sitio.Adjuntar(ListaSitio.Viajes, item, "planilla.jpg", Jpeg());
        _sitio.EditarComo(ListaSitio.Viajes, item, new Dictionary<string, object?> { [CamposSp.EstadoApp] = CamposSp.EstadoAppEnviadoARevision });

        _fabrica.Ocr.ExcepcionAForzar = new HttpRequestException("Azure no responde");
        try
        {
            await CicloAsync();
        }
        finally
        {
            _fabrica.Ocr.ExcepcionAForzar = null;
        }

        var viaje = await DbAsync(db => db.Viajes.AsNoTracking().Include(v => v.Planilla).SingleAsync(v => v.Id == viajeId));
        viaje.Estado.ShouldBe(EstadoViaje.EnRevision);
        viaje.Planilla.ShouldBeNull();
        (await DbAsync(db => db.SoporteArchivos.CountAsync(a => a.ViajeId == viajeId))).ShouldBe(1);
        (await AuditoriasAsync(AccionesAuditoria.PlanillaAppSinLectura, viajeId.ToString())).ShouldBe(1);
    }

    // ------------------------------------------------------------------ Soportes

    [Fact]
    public async Task Soporte_Nuevo_SeRecibeConArchivosYSnapshotSinDuplicar()
    {
        var (c, viajeItem, viajeId) = await ViajeAbiertoAsync();
        var item = _sitio.CrearComo(c.Oid, ListaSitio.Soportes, CamposSoporte(viajeItem));
        var foto = Jpeg();
        _sitio.Adjuntar(ListaSitio.Soportes, item, "peaje.jpg", foto);

        await CicloAsync();
        await CicloAsync();

        var soporte = await DbAsync(db => db.Soportes.AsNoTracking().Include(s => s.Archivos).SingleAsync(s => s.SpItemId == item));
        soporte.ViajeId.ShouldBe(viajeId);
        soporte.Estado.ShouldBe(EstadoSoporte.Leido); // el lector (bloque 6) corre en el mismo ciclo
        soporte.Tipo.ShouldBe(TipoSoporte.TiquetePeaje);
        soporte.ValorConductor.ShouldBe(18_700m);
        soporte.CategoriaConductor.ShouldBe("PEAJES");
        soporte.CapturadoEn.ShouldBe(new DateTime(2026, 11, 2, 13, 45, 10, DateTimeKind.Utc));
        soporte.EditadoDespuesDeEnviar.ShouldBeFalse();
        var archivo = soporte.Archivos.ShouldHaveSingleItem();
        archivo.Sha256.ShouldBe(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(foto)));
        using (var snapshot = System.Text.Json.JsonDocument.Parse(soporte.SnapshotOriginal))
        {
            var raiz = snapshot.RootElement;
            raiz.GetProperty("campos").GetProperty(CamposSp.ValorConductor).GetDecimal().ShouldBe(18_700m);
            raiz.GetProperty("campos").GetProperty(CamposSp.Tipo).GetString().ShouldBe("TiquetePeaje");
            raiz.GetProperty("campos").TryGetProperty(CamposSp.EstadoSistema, out _).ShouldBeFalse(); // solo campos de la app
            var adjunto = raiz.GetProperty("adjuntos").EnumerateArray().ShouldHaveSingleItem();
            adjunto.GetProperty("nombre").GetString().ShouldBe("peaje.jpg");
            adjunto.GetProperty("sha256").GetString().ShouldBe(archivo.Sha256);
        }
        (await DbAsync(db => db.Soportes.CountAsync(s => s.SpItemId == item))).ShouldBe(1);
        (await AuditoriasAsync(AccionesAuditoria.SoporteRecibido, soporte.Id.ToString())).ShouldBe(1);
    }

    [Fact]
    public async Task Soporte_ConListoNo_SeIgnora_YAlPasarASiSeCreaConTodasLasFotosSinMarca()
    {
        var (c, viajeItem, _) = await ViajeAbiertoAsync();
        var campos = CamposSoporte(viajeItem);
        campos.Remove(CamposSp.Listo); // la app no lo envía: queda en No por defecto
        var item = _sitio.CrearComo(c.Oid, ListaSitio.Soportes, campos);
        _sitio.Campos(ListaSitio.Soportes, item)[CamposSp.Listo].ShouldBe(false);
        var primera = Jpeg();
        _sitio.Adjuntar(ListaSitio.Soportes, item, "foto1.jpg", primera);

        // 1. Con una foto y Listo = No: no se crea, no se rechaza y no se le escribe nada.
        await CicloAsync();
        (await DbAsync(db => db.Soportes.AnyAsync(s => s.SpItemId == item))).ShouldBeFalse();
        EscriturasEn(ListaSitio.Soportes, item).ShouldBe(0);
        _sitio.Campos(ListaSitio.Soportes, item).ShouldNotContainKey(CamposSp.EstadoSistema);

        // 2. Termina de subir la segunda foto y pone Listo = Sí: se crea con las dos y sin marca de edición.
        var segunda = Jpeg();
        _sitio.Adjuntar(ListaSitio.Soportes, item, "foto2.jpg", segunda);
        _sitio.EditarComo(ListaSitio.Soportes, item, new Dictionary<string, object?> { [CamposSp.Listo] = true });
        await CicloAsync();
        await CicloAsync(); // las escrituras propias vuelven en el delta y no cuentan

        var soporte = await DbAsync(db => db.Soportes.AsNoTracking().Include(s => s.Archivos).SingleAsync(s => s.SpItemId == item));
        soporte.Archivos.Select(a => a.Sha256).Order().ShouldBe(new[] { primera, segunda }
            .Select(f => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(f))).Order());
        soporte.EditadoDespuesDeEnviar.ShouldBeFalse();
        using (var snapshot = System.Text.Json.JsonDocument.Parse(soporte.SnapshotOriginal))
        {
            snapshot.RootElement.GetProperty("campos").GetProperty(CamposSp.Listo).GetBoolean().ShouldBeTrue();
        }
        (await AuditoriasAsync(AccionesAuditoria.SoporteEditadoDespuesDeEnviar, soporte.Id.ToString())).ShouldBe(0);

        // 3. Una foto nueva después de Listo = Sí sí se marca.
        _sitio.Adjuntar(ListaSitio.Soportes, item, "foto3.jpg", Jpeg());
        await CicloAsync();

        var editado = await DbAsync(db => db.Soportes.AsNoTracking().Include(s => s.Archivos).SingleAsync(s => s.SpItemId == item));
        editado.EditadoDespuesDeEnviar.ShouldBeTrue();
        editado.Archivos.Count.ShouldBe(3);
        editado.SnapshotOriginal.ShouldBe(soporte.SnapshotOriginal);
        (await AuditoriasAsync(AccionesAuditoria.SoporteEditadoDespuesDeEnviar, soporte.Id.ToString())).ShouldBe(1);
    }

    [Fact]
    public async Task Soporte_DeOtroConductorConListoNo_NoSeAuditaHastaQuePaseASi()
    {
        var (_, viajeDeC01, viajeId) = await ViajeAbiertoAsync();
        var c02 = await ConductorAsync();
        var campos = CamposSoporte(viajeDeC01);
        campos[CamposSp.Listo] = false;
        var item = _sitio.CrearComo(c02.Oid, ListaSitio.Soportes, campos);
        _sitio.Adjuntar(ListaSitio.Soportes, item, "foto.jpg", Jpeg());

        await CicloAsync();
        EscriturasEn(ListaSitio.Soportes, item).ShouldBe(0);
        (await AuditoriasAsync(AccionesAuditoria.SoporteSospechoso, viajeId.ToString())).ShouldBe(0);

        _sitio.EditarComo(ListaSitio.Soportes, item, new Dictionary<string, object?> { [CamposSp.Listo] = true });
        await CicloAsync();
        _sitio.Campos(ListaSitio.Soportes, item)[CamposSp.MotivoRechazo].ShouldBe("Este viaje no es tuyo.");
    }

    [Fact]
    public async Task Soporte_AlViajeDeOtroConductor_RechazadoYAuditadoComoSospechoso()
    {
        var (_, viajeDeC01, viajeId) = await ViajeAbiertoAsync();
        var c02 = await ConductorAsync();
        var escriturasEnC01 = EscriturasEn(ListaSitio.Viajes, viajeDeC01);
        var item = _sitio.CrearComo(c02.Oid, ListaSitio.Soportes, CamposSoporte(viajeDeC01));
        _sitio.Adjuntar(ListaSitio.Soportes, item, "foto.jpg", Jpeg());

        await CicloAsync();

        (await DbAsync(db => db.Soportes.AnyAsync(s => s.SpItemId == item))).ShouldBeFalse();
        var campos = _sitio.Campos(ListaSitio.Soportes, item);
        campos[CamposSp.EstadoSistema].ShouldBe("Rechazado");
        campos[CamposSp.MotivoRechazo].ShouldBe("Este viaje no es tuyo.");
        (await DbAsync(db => db.Auditoria.CountAsync(a => a.Accion == AccionesAuditoria.SoporteSospechoso && a.EntidadId == viajeId.ToString() && !a.Exito)))
            .ShouldBe(1);
        EscriturasEn(ListaSitio.Viajes, viajeDeC01).ShouldBe(escriturasEnC01); // el intento de C02 no escribe nada en el elemento de C01
    }

    [Fact]
    public async Task Soporte_AlViajeDeOtroConductor_EnDosCiclos_SeAuditaUnaSolaVez()
    {
        var (_, viajeDeC01, viajeId) = await ViajeAbiertoAsync();
        var c02 = await ConductorAsync();
        var item = _sitio.CrearComo(c02.Oid, ListaSitio.Soportes, CamposSoporte(viajeDeC01));
        _sitio.Adjuntar(ListaSitio.Soportes, item, "foto.jpg", Jpeg());

        // El rechazo escribe en el elemento y vuelve en el delta del segundo ciclo.
        await CicloAsync();
        await CicloAsync();

        (await DbAsync(db => db.Soportes.AnyAsync(s => s.SpItemId == item))).ShouldBeFalse();
        _sitio.Campos(ListaSitio.Soportes, item)[CamposSp.MotivoRechazo].ShouldBe("Este viaje no es tuyo.");
        (await DbAsync(db => db.Auditoria.CountAsync(a => a.Accion == AccionesAuditoria.SoporteSospechoso && a.EntidadId == viajeId.ToString())))
            .ShouldBe(1);
    }

    [Fact]
    public async Task Soporte_DeViajeAprobado_Rechazado()
    {
        var (c, viajeItem, viajeId) = await ViajeAbiertoAsync();
        await DbAsync(db => db.Viajes.Where(v => v.Id == viajeId).ExecuteUpdateAsync(s => s.SetProperty(v => v.Estado, EstadoViaje.Aprobado)));
        var item = _sitio.CrearComo(c.Oid, ListaSitio.Soportes, CamposSoporte(viajeItem));
        _sitio.Adjuntar(ListaSitio.Soportes, item, "foto.jpg", Jpeg());

        await CicloAsync();

        (await DbAsync(db => db.Soportes.AnyAsync(s => s.SpItemId == item))).ShouldBeFalse();
        _sitio.Campos(ListaSitio.Soportes, item)[CamposSp.MotivoRechazo].ShouldBe("El viaje ya fue aprobado y no recibe más soportes.");
    }

    [Fact]
    public async Task Soporte_DeViajeAprobado_DejaUnaAlertaA15AunqueVuelvaEnElDelta()
    {
        var (c, viajeItem, viajeId) = await ViajeAbiertoAsync();
        await DbAsync(db => db.Viajes.Where(v => v.Id == viajeId).ExecuteUpdateAsync(s => s.SetProperty(v => v.Estado, EstadoViaje.Aprobado)));
        var item = _sitio.CrearComo(c.Oid, ListaSitio.Soportes, CamposSoporte(viajeItem, 45_000m));
        _sitio.Adjuntar(ListaSitio.Soportes, item, "foto.jpg", Jpeg());

        // El rechazo escribe en el elemento y vuelve en el delta del segundo ciclo.
        await CicloAsync();
        await CicloAsync();

        var alertas = await DbAsync(db => db.AlertasViaje.AsNoTracking().Where(a => a.ViajeId == viajeId && a.Codigo == "A15").ToListAsync());
        var a15 = alertas.ShouldHaveSingleItem();
        a15.Clave.ShouldBe($"A15:sp:{item}");
        a15.Estado.ShouldBe(EstadoAlerta.Abierta);
        a15.Detalle.ShouldContain("$45.000");
        // Nada de la alerta se publica: el conductor solo ve el rechazo.
        _sitio.Campos(ListaSitio.Soportes, item).Values.OfType<string>().ShouldAllBe(v => !v.Contains("A15") && !v.Contains("alerta"));
    }

    [Fact]
    public async Task Soporte_ReciboInformalSinDocumento_IngestaYLecturaDejanA12()
    {
        var (c, viajeItem, viajeId) = await ViajeAbiertoAsync();
        var campos = CamposSoporte(viajeItem, 30_000m, "ReciboInformal");
        campos[CamposSp.NombreVendedor] = "TIENDA DE LA VIA";
        var item = _sitio.CrearComo(c.Oid, ListaSitio.Soportes, campos);
        _sitio.Adjuntar(ListaSitio.Soportes, item, "recibo.jpg", Jpeg());

        await CicloAsync();

        var soporte = await DbAsync(db => db.Soportes.AsNoTracking().SingleAsync(s => s.SpItemId == item));
        soporte.Estado.ShouldBe(EstadoSoporte.Leido);
        var a12 = await DbAsync(db => db.AlertasViaje.AsNoTracking().SingleAsync(a => a.ViajeId == viajeId && a.Codigo == "A12"));
        a12.Clave.ShouldBe($"A12:soporte:{soporte.Id}");
        a12.SoporteId.ShouldBe(soporte.Id);
        a12.Detalle.ShouldContain("no tiene el documento");
    }

    [Fact]
    public async Task Soporte_SinFoto_QuedaPendienteYSeRecibeAlAdjuntarla()
    {
        var (c, viajeItem, _) = await ViajeAbiertoAsync();
        var item = _sitio.CrearComo(c.Oid, ListaSitio.Soportes, CamposSoporte(viajeItem));

        await CicloAsync();
        _sitio.Campos(ListaSitio.Soportes, item)[CamposSp.EstadoSistema].ShouldBe("Pendiente");
        (await DbAsync(db => db.Soportes.AnyAsync(s => s.SpItemId == item))).ShouldBeFalse();

        _sitio.Adjuntar(ListaSitio.Soportes, item, "foto.jpg", Jpeg());
        await CicloAsync();
        (await DbAsync(db => db.Soportes.AnyAsync(s => s.SpItemId == item))).ShouldBeTrue();
    }

    [Fact]
    public async Task Soporte_EditadoDespuesDeEnviar_SeMarcaConservaSnapshotYAgregaArchivos()
    {
        var (c, viajeItem, _) = await ViajeAbiertoAsync();
        var item = _sitio.CrearComo(c.Oid, ListaSitio.Soportes, CamposSoporte(viajeItem, valor: 18_700m));
        var original = Jpeg();
        _sitio.Adjuntar(ListaSitio.Soportes, item, "foto.jpg", original);
        await CicloAsync();
        var snapshot = await DbAsync(db => db.Soportes.Where(s => s.SpItemId == item).Select(s => s.SnapshotOriginal).SingleAsync());

        // El conductor cambia el valor y reemplaza la foto.
        _sitio.EditarComo(ListaSitio.Soportes, item, new Dictionary<string, object?> { [CamposSp.ValorConductor] = 87_000m });
        _sitio.QuitarAdjunto(ListaSitio.Soportes, item, "foto.jpg");
        _sitio.Adjuntar(ListaSitio.Soportes, item, "foto2.jpg", Jpeg());
        await CicloAsync();
        await CicloAsync();

        var soporte = await DbAsync(db => db.Soportes.AsNoTracking().Include(s => s.Archivos).SingleAsync(s => s.SpItemId == item));
        soporte.EditadoDespuesDeEnviar.ShouldBeTrue();
        soporte.SnapshotOriginal.ShouldBe(snapshot);          // el snapshot no se toca
        soporte.ValorConductor.ShouldBe(18_700m);             // manda lo que llegó primero
        soporte.Archivos.Count.ShouldBe(2);                   // el original se conserva
        soporte.Archivos.ShouldContain(a => a.Sha256 == Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(original)));

        var detalle = await DbAsync(db => db.Auditoria.Where(a => a.Accion == AccionesAuditoria.SoporteEditadoDespuesDeEnviar && a.EntidadId == soporte.Id.ToString())
            .Select(a => a.Detalle).ToListAsync());
        var unico = detalle.ShouldHaveSingleItem();
        unico.ShouldNotBeNull();
        unico.ShouldContain("ValorConductor");
        unico.ShouldContain("18700");
        unico.ShouldContain("87000");
    }

    [Fact]
    public async Task Soporte_EscriturasDelBackend_NoCuentanComoEdicion()
    {
        var (c, viajeItem, _) = await ViajeAbiertoAsync();
        var item = _sitio.CrearComo(c.Oid, ListaSitio.Soportes, CamposSoporte(viajeItem));
        _sitio.Adjuntar(ListaSitio.Soportes, item, "foto.jpg", Jpeg());
        await CicloAsync();

        // Lo que escribe el backend (bloques 6 y 7) vuelve en el delta como un cambio.
        await _sitio.ActualizarCamposAsync(ListaSitio.Soportes, item, new Dictionary<string, object?>
        {
            [CamposSp.IdSistema] = 1, [CamposSp.EstadoSistema] = "Leido", [CamposSp.ValorLeido] = 18_700m, [CamposSp.ProveedorLeido] = "PEAJE",
        });
        var descargasAntes = _sitio.Llamadas.Count(l => l == "DescargarAdjunto");
        await CicloAsync();

        var soporte = await DbAsync(db => db.Soportes.AsNoTracking().Include(s => s.Archivos).SingleAsync(s => s.SpItemId == item));
        soporte.EditadoDespuesDeEnviar.ShouldBeFalse();
        soporte.Archivos.Count.ShouldBe(1);
        _sitio.Llamadas.Count(l => l == "DescargarAdjunto").ShouldBe(descargasAntes); // ni siquiera descarga
        (await AuditoriasAsync(AccionesAuditoria.SoporteEditadoDespuesDeEnviar, soporte.Id.ToString())).ShouldBe(0);
    }

    [Fact]
    public async Task Soporte_FotoReemplazadaConElMismoNombreYLuegoEscrituraDelBackend_SeDetectaPorLasVersiones()
    {
        var (c, viajeItem, _) = await ViajeAbiertoAsync();
        var item = _sitio.CrearComo(c.Oid, ListaSitio.Soportes, CamposSoporte(viajeItem));
        var original = Jpeg();
        _sitio.Adjuntar(ListaSitio.Soportes, item, "foto.jpg", original);
        await CicloAsync();

        // El conductor cambia la foto por otra con el mismo nombre (la huella no cambia) y, antes de
        // la siguiente sincronización, el backend escribe en el elemento (lastModifiedBy = aplicación).
        var reemplazo = Jpeg();
        _sitio.Adjuntar(ListaSitio.Soportes, item, "foto.jpg", reemplazo);
        await _sitio.ActualizarCamposAsync(ListaSitio.Soportes, item, new Dictionary<string, object?> { [CamposSp.EstadoSistema] = "Recibido" });
        await CicloAsync();
        await CicloAsync();

        var soporte = await DbAsync(db => db.Soportes.AsNoTracking().Include(s => s.Archivos).SingleAsync(s => s.SpItemId == item));
        soporte.EditadoDespuesDeEnviar.ShouldBeTrue();
        soporte.Archivos.Select(a => a.Sha256).ShouldBe(
            [Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(original)),
             Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(reemplazo))], ignoreOrder: true);
        (await AuditoriasAsync(AccionesAuditoria.SoporteEditadoDespuesDeEnviar, soporte.Id.ToString())).ShouldBe(1);
    }

    [Fact]
    public async Task Soporte_SoloEscrituraDelBackend_ConsultaVersionesPeroNoDescarga()
    {
        var (c, viajeItem, _) = await ViajeAbiertoAsync();
        var item = _sitio.CrearComo(c.Oid, ListaSitio.Soportes, CamposSoporte(viajeItem));
        _sitio.Adjuntar(ListaSitio.Soportes, item, "foto.jpg", Jpeg());
        await CicloAsync();

        await _sitio.ActualizarCamposAsync(ListaSitio.Soportes, item, new Dictionary<string, object?> { [CamposSp.ValorLeido] = 18_700m });
        var versionesAntes = _sitio.Llamadas.Count(l => l == "ListarVersiones");
        var descargasAntes = _sitio.Llamadas.Count(l => l == "DescargarAdjunto");
        await CicloAsync();

        _sitio.Llamadas.Count(l => l == "ListarVersiones").ShouldBe(versionesAntes + 1);
        _sitio.Llamadas.Count(l => l == "DescargarAdjunto").ShouldBe(descargasAntes);
        (await DbAsync(db => db.Soportes.Where(s => s.SpItemId == item).Select(s => s.EditadoDespuesDeEnviar).SingleAsync())).ShouldBeFalse();
    }

    [Fact]
    public async Task AdjuntosConNombreRepetido_SeRechazanEnSoportesYEnLaPlanilla()
    {
        var (c, viajeItem, viajeId) = await ViajeAbiertoAsync();
        var soporte = _sitio.CrearComo(c.Oid, ListaSitio.Soportes, CamposSoporte(viajeItem));
        _sitio.Adjuntar(ListaSitio.Soportes, soporte, "foto.jpg", Jpeg());
        _sitio.AdjuntarConNombreRepetido(ListaSitio.Soportes, soporte, "foto.jpg", Jpeg());

        _sitio.Adjuntar(ListaSitio.Viajes, viajeItem, "planilla.jpg", Jpeg());
        _sitio.AdjuntarConNombreRepetido(ListaSitio.Viajes, viajeItem, "PLANILLA.jpg", Jpeg());
        _sitio.EditarComo(ListaSitio.Viajes, viajeItem, new Dictionary<string, object?> { [CamposSp.EstadoApp] = CamposSp.EstadoAppEnviadoARevision });

        await CicloAsync();

        (await DbAsync(db => db.Soportes.AnyAsync(s => s.SpItemId == soporte))).ShouldBeFalse();
        _sitio.Campos(ListaSitio.Soportes, soporte)[CamposSp.MotivoRechazo].ShouldBe(SincronizadorSharePoint.MensajeNombresRepetidos);
        (await DbAsync(db => db.Viajes.Where(v => v.Id == viajeId).Select(v => v.Estado).SingleAsync())).ShouldBe(EstadoViaje.Abierto);
        (await DbAsync(db => db.SoporteArchivos.AnyAsync(a => a.ViajeId == viajeId))).ShouldBeFalse();
        _sitio.Campos(ListaSitio.Viajes, viajeItem)[CamposSp.MensajeSistema].ShouldBe(SincronizadorSharePoint.MensajeNombresRepetidos);
    }

    // ------------------------------------------------------------------ Reportes y borrados

    [Fact]
    public async Task Reporte_SeCreaAuditaYSoloSeVinculaAUnViajePropio()
    {
        var (c, viajeItem, viajeId) = await ViajeAbiertoAsync();
        var (_, viajeAjeno, _) = await ViajeAbiertoAsync();
        var propio = _sitio.CrearComo(c.Oid, ListaSitio.Reportes, new Dictionary<string, object?>
        {
            [CamposSp.Tipo] = "TrasladoFaltante", [CamposSp.ViajeLookupId] = viajeItem, [CamposSp.Valor] = 200_000m,
            [CamposSp.Fecha] = "2026-11-05T05:00:00Z", [CamposSp.Nota] = "No me llegó",
        });
        var ajeno = _sitio.CrearComo(c.Oid, ListaSitio.Reportes, new Dictionary<string, object?>
        {
            [CamposSp.Tipo] = "Otro", [CamposSp.ViajeLookupId] = viajeAjeno,
        });

        await CicloAsync();
        await CicloAsync();

        var reportes = await DbAsync(db => db.ReportesConductor.AsNoTracking().Where(r => r.ConductorId == c.Id).OrderBy(r => r.SpItemId).ToListAsync());
        reportes.Count.ShouldBe(2);
        reportes[0].SpItemId.ShouldBe(propio);
        reportes[0].Tipo.ShouldBe(TipoReporteConductor.TrasladoFaltante);
        reportes[0].ViajeId.ShouldBe(viajeId);
        reportes[0].Valor.ShouldBe(200_000m);
        reportes[0].Fecha.ShouldBe(new DateOnly(2026, 11, 5));
        reportes[0].Estado.ShouldBe(EstadoReporteConductor.Pendiente);
        reportes[1].SpItemId.ShouldBe(ajeno);
        reportes[1].ViajeId.ShouldBeNull();
        (await AuditoriasAsync(AccionesAuditoria.ReporteConductorRecibido, reportes[0].Id.ToString())).ShouldBe(1);
    }

    [Fact]
    public async Task ElementoBorrado_SoloSeAuditaYNoSeBorraNada()
    {
        var (c, viajeItem, _) = await ViajeAbiertoAsync();
        var item = _sitio.CrearComo(c.Oid, ListaSitio.Soportes, CamposSoporte(viajeItem));
        _sitio.Adjuntar(ListaSitio.Soportes, item, "foto.jpg", Jpeg());
        await CicloAsync();

        _sitio.Eliminar(ListaSitio.Soportes, item);
        await CicloAsync();

        (await DbAsync(db => db.Soportes.AnyAsync(s => s.SpItemId == item))).ShouldBeTrue();
        (await DbAsync(db => db.Auditoria.CountAsync(a => a.Accion == AccionesAuditoria.ElementoSharePointEliminado
            && a.Entidad == "Soportes" && a.EntidadId == item.ToString()))).ShouldBe(1);
    }

    // ------------------------------------------------------------------ errores, reanudación y bloqueo

    [Fact]
    public async Task Error429EnMitadDeLaPaginacion_SeReanudaDesdeElDeltaLinkSinDuplicar()
    {
        var c = await ConductorAsync();
        // Deja todas las listas al día (dos veces: los avisos del primer ciclo vuelven en el delta).
        // Así cada lista necesita una sola lectura.
        await CicloAsync();
        await CicloAsync();

        var items = Enumerable.Range(0, 3)
            .Select(i => _sitio.CrearComo(c.Oid, ListaSitio.Reportes, new Dictionary<string, object?> { [CamposSp.Tipo] = "Otro", [CamposSp.Nota] = $"R{i}" }))
            .ToList();
        var tamano = _sitio.TamanoPagina;
        _sitio.TamanoPagina = 1;
        try
        {
            // Perfiles, Viajes y Soportes leen bien; Reportes lee la primera página y falla en la segunda.
            _sitio.FallarProximas(1, "LeerCambios", despuesDe: 4);
            var primero = await CicloAsync();

            var reportes = primero.Listas.Single(l => l.Lista == ListaSitio.Reportes);
            reportes.DeltaAvanzado.ShouldBeFalse();
            reportes.UltimoError.ShouldNotBeNull();
            (await DbAsync(db => db.ReportesConductor.CountAsync(r => r.ConductorId == c.Id))).ShouldBe(1);
            (await DbAsync(db => db.SyncEstados.Where(s => s.Lista == "Reportes").Select(s => s.UltimoError).SingleAsync())).ShouldNotBeNull();

            var segundo = await CicloAsync();

            segundo.Listas.Single(l => l.Lista == ListaSitio.Reportes).DeltaAvanzado.ShouldBeTrue();
            (await DbAsync(db => db.ReportesConductor.Where(r => r.ConductorId == c.Id).Select(r => r.SpItemId!.Value).OrderBy(x => x).ToListAsync()))
                .ShouldBe(items);
            (await DbAsync(db => db.SyncEstados.Where(s => s.Lista == "Reportes").Select(s => s.UltimoError).SingleAsync())).ShouldBeNull();
        }
        finally
        {
            _sitio.TamanoPagina = tamano;
            _sitio.FallarProximas(0);
        }
    }

    [Fact]
    public async Task ErrorEnUnElemento_SeRegistraYNoFrenaALosDemas()
    {
        var (c, viajeItem, _) = await ViajeAbiertoAsync();
        var conError = _sitio.CrearComo(c.Oid, ListaSitio.Soportes, CamposSoporte(viajeItem));
        _sitio.Adjuntar(ListaSitio.Soportes, conError, "foto.jpg", Jpeg());
        var bien = _sitio.CrearComo(c.Oid, ListaSitio.Soportes, CamposSoporte(viajeItem, valor: 5_000m));
        _sitio.Adjuntar(ListaSitio.Soportes, bien, "foto.jpg", Jpeg());

        _sitio.FallarProximas(1, "DescargarAdjunto", codigoHttp: 404);
        var resultado = await CicloAsync();

        (await DbAsync(db => db.Soportes.AnyAsync(s => s.SpItemId == conError))).ShouldBeFalse();
        (await DbAsync(db => db.Soportes.AnyAsync(s => s.SpItemId == bien))).ShouldBeTrue();
        var soportes = resultado.Listas.Single(l => l.Lista == ListaSitio.Soportes);
        soportes.ConError.ShouldBe(1);
        soportes.UltimoError!.ShouldContain($"#{conError}");
        soportes.DeltaAvanzado.ShouldBeTrue(); // un 404 no se arregla reintentando
        (await DbAsync(db => db.Auditoria.CountAsync(a => a.Accion == AccionesAuditoria.ErrorSincronizacionSharePoint && a.EntidadId == conError.ToString())))
            .ShouldBe(1);
        // H24: no se pierde en silencio.
        (await DbAsync(db => db.ElementosDetenidosSharePoint.CountAsync(d => d.SpItemId == conError && d.LiberadoEn == null && d.Motivo == MotivoDetencion.ErrorPermanente)))
            .ShouldBe(1);
    }

    /// <summary>H24: un soporte que falla con un error permanente queda detenido, con aviso al conductor; al corregirlo, entra solo.</summary>
    [Fact]
    public async Task H24_ErrorPermanente_DetieneYAvisa_YAlCorregirloEntraSolo()
    {
        var (c, viajeItem, _) = await ViajeAbiertoAsync();
        var item = _sitio.CrearComo(c.Oid, ListaSitio.Soportes, CamposSoporte(viajeItem));
        _sitio.Adjuntar(ListaSitio.Soportes, item, "foto.jpg", Jpeg());
        try
        {
            _sitio.FallarProximas(100, "DescargarAdjunto", codigoHttp: 404); // falla siempre igual
            var primero = await CicloAsync();
            var segundo = await CicloAsync();

            (await DbAsync(db => db.Soportes.AnyAsync(s => s.SpItemId == item))).ShouldBeFalse();
            primero.Listas.Single(l => l.Lista == ListaSitio.Soportes).DeltaAvanzado.ShouldBeTrue();
            var detenido = await DbAsync(db => db.ElementosDetenidosSharePoint.AsNoTracking().SingleAsync(d => d.Lista == "Soportes" && d.SpItemId == item));
            detenido.Motivo.ShouldBe(MotivoDetencion.ErrorPermanente);
            detenido.LiberadoEn.ShouldBeNull();
            detenido.CreadoPor.ShouldBe(c.Oid);
            detenido.Error.ShouldNotBeNullOrWhiteSpace();
            _sitio.Campos(ListaSitio.Soportes, item)[CamposSp.MotivoRechazo].ShouldBe(SincronizadorSharePoint.MensajeErrorPermanente);
            (await DbAsync(db => db.PublicacionesPendientes.AnyAsync(p => p.ConductorId == c.Id && p.Motivo == "ElementoDetenido"))).ShouldBeTrue();
            segundo.Listas.Single(l => l.Lista == ListaSitio.Soportes).ConError.ShouldBeLessThanOrEqualTo(1);
        }
        finally
        {
            _sitio.FallarProximas(0);
        }

        // El conductor lo corrige (vuelve a guardar): entra y la detención se cierra sola, sin aviso.
        _sitio.EditarComo(ListaSitio.Soportes, item, new Dictionary<string, object?> { [CamposSp.Nota] = "Corregido" }, c.Oid);
        await CicloAsync();

        (await DbAsync(db => db.Soportes.Where(s => s.SpItemId == item).Select(s => s.Nota).SingleAsync())).ShouldBe("Corregido");
        var cerrado = await DbAsync(db => db.ElementosDetenidosSharePoint.AsNoTracking().SingleAsync(d => d.Lista == "Soportes" && d.SpItemId == item));
        cerrado.LiberadoEn.ShouldNotBeNull();
        cerrado.ProcesadoEn.ShouldNotBeNull();
        cerrado.ComentarioLiberacion.ShouldBe(SincronizadorSharePoint.ComentarioErrorCorregido);
        (_sitio.Campos(ListaSitio.Soportes, item).GetValueOrDefault(CamposSp.MotivoRechazo) as string).ShouldBeNullOrEmpty();
    }

    /// <summary>H24: liberado sin corregirlo, se reintenta y, si vuelve a fallar, queda detenido otra vez.</summary>
    [Fact]
    public async Task H24_LiberadoQueVuelveAFallar_QuedaDetenidoOtraVez()
    {
        var (c, viajeItem, _) = await ViajeAbiertoAsync();
        var item = _sitio.CrearComo(c.Oid, ListaSitio.Soportes, CamposSoporte(viajeItem));
        _sitio.Adjuntar(ListaSitio.Soportes, item, "foto.jpg", Jpeg());
        try
        {
            _sitio.FallarProximas(100, "DescargarAdjunto", codigoHttp: 404);
            await CicloAsync();
            await DbAsync(db => db.ElementosDetenidosSharePoint.Where(d => d.SpItemId == item && d.Lista == "Soportes")
                .ExecuteUpdateAsync(u => u.SetProperty(d => d.LiberadoEn, DateTime.UtcNow).SetProperty(d => d.ComentarioLiberacion, "Reintentar")));

            await CicloAsync();
        }
        finally
        {
            _sitio.FallarProximas(0);
        }

        var filas = await DbAsync(db => db.ElementosDetenidosSharePoint.AsNoTracking().Where(d => d.Lista == "Soportes" && d.SpItemId == item).OrderBy(d => d.Id).ToListAsync());
        filas.Count.ShouldBe(2);
        filas[0].ProcesadoEn.ShouldNotBeNull();
        filas[1].LiberadoEn.ShouldBeNull();
        filas[1].Motivo.ShouldBe(MotivoDetencion.ErrorPermanente);
        (await DbAsync(db => db.Soportes.AnyAsync(s => s.SpItemId == item))).ShouldBeFalse();
    }

    /// <summary>
    /// H38 (tope): un elemento que falla de forma transitoria en 10 ciclos seguidos se detiene con el motivo
    /// "Error al guardar" y el último error; mientras tanto el delta no avanza y no se detiene.
    /// </summary>
    [Fact]
    public async Task H38_DiezCiclosSeguidosConErrorTransitorio_SeDetieneConElUltimoError()
    {
        var (c, viajeItem, _) = await ViajeAbiertoAsync();
        await CicloAsync(); // consume los ecos de lo publicado
        var item = _sitio.CrearComo(c.Oid, ListaSitio.Soportes, CamposSoporte(viajeItem));
        _sitio.Adjuntar(ListaSitio.Soportes, item, "foto.jpg", Jpeg());
        try
        {
            _sitio.FallarProximas(100, "DescargarAdjunto", codigoHttp: 503);
            for (var ciclo = 1; ciclo < SincronizadorSharePoint.MaxFallosTransitorios; ciclo++)
            {
                var r = await CicloAsync();
                r.Listas.Single(l => l.Lista == ListaSitio.Soportes).DeltaAvanzado.ShouldBeFalse($"ciclo {ciclo}");
                (await DbAsync(db => db.ElementosDetenidosSharePoint.AnyAsync(d => d.SpItemId == item && d.Lista == "Soportes"))).ShouldBeFalse($"ciclo {ciclo}");
                (await DbAsync(db => db.FallosTransitoriosSharePoint.Where(f => f.Lista == "Soportes" && f.SpItemId == item).Select(f => f.Consecutivos).SingleAsync()))
                    .ShouldBe(ciclo);
            }

            var decimo = await CicloAsync();

            decimo.Listas.Single(l => l.Lista == ListaSitio.Soportes).DeltaAvanzado.ShouldBeTrue();
            var detenido = await DbAsync(db => db.ElementosDetenidosSharePoint.AsNoTracking().SingleAsync(d => d.Lista == "Soportes" && d.SpItemId == item));
            detenido.Motivo.ShouldBe(MotivoDetencion.ErrorPermanente);
            detenido.Error.ShouldNotBeNull();
            detenido.Error.ShouldContain("503");
            detenido.Error.ShouldContain($"{SincronizadorSharePoint.MaxFallosTransitorios} ciclos seguidos");
            _sitio.Campos(ListaSitio.Soportes, item)[CamposSp.MotivoRechazo].ShouldBe(SincronizadorSharePoint.MensajeErrorPermanente);
            (await DbAsync(db => db.FallosTransitoriosSharePoint.AnyAsync(f => f.Lista == "Soportes" && f.SpItemId == item))).ShouldBeFalse();
        }
        finally
        {
            _sitio.FallarProximas(0);
        }
    }

    /// <summary>H38 (tope): los ciclos tienen que ser seguidos: si el elemento entra, la cuenta se borra.</summary>
    [Fact]
    public async Task H38_FallosTransitoriosQueLuegoEntran_NoSeDetieneYLaCuentaSeBorra()
    {
        var (c, viajeItem, _) = await ViajeAbiertoAsync();
        await CicloAsync();
        var item = _sitio.CrearComo(c.Oid, ListaSitio.Soportes, CamposSoporte(viajeItem));
        _sitio.Adjuntar(ListaSitio.Soportes, item, "foto.jpg", Jpeg());
        try
        {
            _sitio.FallarProximas(100, "DescargarAdjunto", codigoHttp: 503);
            for (var ciclo = 1; ciclo < SincronizadorSharePoint.MaxFallosTransitorios; ciclo++) await CicloAsync();
        }
        finally
        {
            _sitio.FallarProximas(0);
        }
        await CicloAsync();

        (await DbAsync(db => db.Soportes.AnyAsync(s => s.SpItemId == item))).ShouldBeTrue();
        (await DbAsync(db => db.FallosTransitoriosSharePoint.AnyAsync(f => f.Lista == "Soportes" && f.SpItemId == item))).ShouldBeFalse();
        (await DbAsync(db => db.ElementosDetenidosSharePoint.AnyAsync(d => d.Lista == "Soportes" && d.SpItemId == item))).ShouldBeFalse();
    }

    /// <summary>
    /// H18 (sincronización) y H24: los caracteres de control de los textos de SharePoint se quitan antes de
    /// guardar (salvo tabulación y saltos de línea). Antes, un NUL hacía fallar el soporte para siempre.
    /// </summary>
    [Fact]
    public async Task H18_TextoConNulYCaracteresDeControl_SeGuardaSinEllos()
    {
        var (c, viajeItem, _) = await ViajeAbiertoAsync();
        var campos = CamposSoporte(viajeItem);
        campos[CamposSp.Nota] = "a\0b\u0001c\td\r\ne\u007f";
        campos[CamposSp.NombreVendedor] = "\0\0";
        var item = _sitio.CrearComo(c.Oid, ListaSitio.Soportes, campos);
        _sitio.Adjuntar(ListaSitio.Soportes, item, "foto.jpg", Jpeg());

        var resultado = await CicloAsync();

        resultado.Listas.Single(l => l.Lista == ListaSitio.Soportes).ConError.ShouldBe(0);
        var soporte = await DbAsync(db => db.Soportes.AsNoTracking().SingleAsync(s => s.SpItemId == item));
        soporte.Nota.ShouldBe("abc\td\r\ne");
        soporte.NombreVendedor.ShouldBeNull(); // solo controles: vacío
        soporte.SnapshotOriginal.ShouldNotContain("\\u0000");
        (await DbAsync(db => db.ElementosDetenidosSharePoint.AnyAsync(d => d.Lista == "Soportes" && d.SpItemId == item))).ShouldBeFalse();
    }

    [Fact]
    public async Task AdvisoryLock_ConOtroProcesoSincronizando_NoHaceNada()
    {
        var c = await ConductorAsync();
        var perfil = _sitio.CrearComo(c.Oid, ListaSitio.Perfiles, new Dictionary<string, object?>());
        var cadena = await DbAsync(db => Task.FromResult(db.Database.GetConnectionString()!));

        await using var otro = new NpgsqlConnection(cadena);
        await otro.OpenAsync();
        await using (var tomar = new NpgsqlCommand($"SELECT pg_advisory_lock({SincronizadorSharePoint.ClaveBloqueo})", otro))
        {
            await tomar.ExecuteNonQueryAsync();
        }

        var resultado = await CicloAsync();
        resultado.Ejecutado.ShouldBeFalse();
        (await DbAsync(db => db.PerfilesSharePoint.AnyAsync(p => p.SpItemId == perfil))).ShouldBeFalse();

        await using (var soltar = new NpgsqlCommand($"SELECT pg_advisory_unlock({SincronizadorSharePoint.ClaveBloqueo})", otro))
        {
            await soltar.ExecuteNonQueryAsync();
        }
        (await CicloAsync()).Ejecutado.ShouldBeTrue();
        (await DbAsync(db => db.PerfilesSharePoint.AnyAsync(p => p.SpItemId == perfil))).ShouldBeTrue();
    }
}
