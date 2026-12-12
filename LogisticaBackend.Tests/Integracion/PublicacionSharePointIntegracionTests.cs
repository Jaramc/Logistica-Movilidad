using System.Net;
using System.Runtime.CompilerServices;
using LogisticaBackend.Auth;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Services;
using LogisticaBackend.Services.LecturaSoportes;
using LogisticaBackend.SharePoint;
using LogisticaBackend.SharePoint.Sincronizacion;
using LogisticaBackend.Tests.Integracion.Infraestructura;
using LogisticaBackend.Tests.LecturaSoportes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace LogisticaBackend.Tests.Integracion;

/// <summary>Bloque 7 de la fase 2: outbox en la misma transacción y publicación hacia los elementos del conductor.</summary>
[Collection(ColeccionIntegracion.Nombre)]
public class PublicacionSharePointIntegracionTests
{
    private readonly FabricaApi _fabrica;
    private readonly SitioViajesFalso _sitio;

    public PublicacionSharePointIntegracionTests(PostgresFixture postgres)
    {
        _fabrica = Fabricas.SharePoint(postgres);
        _sitio = _fabrica.Services.GetRequiredService<SitioViajesFalso>();
        _fabrica.AzureSoportes.Disponible = true;
        _fabrica.AzureSoportes.FallarSiempre = null;
        _sitio.FallarProximas(0);
    }

    private Task<ResultadoSincronizacion> CicloAsync() =>
        Sembrador.EnScopeAsync(_fabrica, sp => sp.GetRequiredService<SincronizadorSharePoint>().EjecutarCicloAsync());

    private Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> consulta) =>
        Sembrador.EnScopeAsync(_fabrica, sp => consulta(sp.GetRequiredService<AppDbContext>()));

    private Task<T> CuentaAsync<T>(Func<ICuentaConductorService, Task<T>> accion) =>
        Sembrador.EnScopeAsync(_fabrica, sp => accion(sp.GetRequiredService<ICuentaConductorService>()));

    private Task<int> PendientesAsync(int conductorId) =>
        DbAsync(db => db.PublicacionesPendientes.CountAsync(p => p.ConductorId == conductorId && p.PublicadoEn == null));

    private static string PlacaAleatoria() =>
        $"{string.Concat(Enumerable.Range(0, 3).Select(_ => (char)('A' + Random.Shared.Next(26))))}{Random.Shared.Next(0, 1000):000}";

    private sealed record Escenario(Guid Oid, int ConductorId, int PerfilItem, int ViajeItem, int ViajeId, int SoporteItem, int SoporteId, int ReporteItem);

    /// <summary>Conductor de la app con perfil, viaje, un soporte leído por Azure y un reporte, todo ya ingresado.</summary>
    private async Task<Escenario> EscenarioAsync(string fotoDe = "1", [CallerMemberName] string prueba = "")
    {
        var oid = Guid.NewGuid();
        var placa = PlacaAleatoria();
        var conductorId = await DbAsync(async db =>
        {
            var c = new Conductor
            {
                Codigo = $"P{Random.Shared.Next(1_000_000, 9_999_999)}", NombreCompleto = "CONDUCTOR PUBLICACION",
                Cedula = Random.Shared.Next(100_000_000, 999_999_999).ToString(), EntraObjectId = oid,
            };
            db.Conductores.Add(c);
            db.Vehiculos.Add(new Vehiculo { Placa = placa });
            await db.SaveChangesAsync();
            return c.Id;
        });
        var placaItem = await _sitio.CrearPlacaAsync(placa);
        var perfil = _sitio.CrearComo(oid, ListaSitio.Perfiles, new Dictionary<string, object?>());
        var viajeItem = _sitio.CrearComo(oid, ListaSitio.Viajes, new Dictionary<string, object?>
        {
            [CamposSp.PlacaLookupId] = placaItem, [CamposSp.Origen] = "BOGOTA", [CamposSp.Destino] = "CALI", [CamposSp.Cliente] = "CLIENTE",
            [CamposSp.Flete] = 1_000_000, [CamposSp.FechaInicio] = "2026-11-01T05:00:00Z", [CamposSp.EstadoApp] = CamposSp.EstadoAppAbierto,
        });
        await CicloAsync();

        var foto = ImagenesQr.FotoSinQr(prueba, fotoDe);
        _fabrica.AzureSoportes.Programar(foto, new LecturaAzure(18_700m, "800197268-4", "PEAJE DE PRUEBA", new DateOnly(2026, 11, 2), 0.95m));
        var soporteItem = _sitio.CrearComo(oid, ListaSitio.Soportes, new Dictionary<string, object?>
        {
            [CamposSp.ViajeLookupId] = viajeItem, [CamposSp.Tipo] = "TiquetePeaje", [CamposSp.ValorConductor] = 18_700m, [CamposSp.Listo] = true,
        });
        _sitio.Adjuntar(ListaSitio.Soportes, soporteItem, "peaje.jpg", foto);
        var reporte = _sitio.CrearComo(oid, ListaSitio.Reportes, new Dictionary<string, object?> { [CamposSp.Tipo] = "Otro", [CamposSp.Nota] = "Hola" });
        await CicloAsync();

        var viajeId = await DbAsync(db => db.Viajes.Where(v => v.SpItemId == viajeItem).Select(v => v.Id).SingleAsync());
        var soporteId = await DbAsync(db => db.Soportes.Where(s => s.SpItemId == soporteItem).Select(s => s.Id).SingleAsync());
        return new Escenario(oid, conductorId, perfil, viajeItem, viajeId, soporteItem, soporteId, reporte);
    }

    // ------------------------------------------------------------------ outbox

    [Fact]
    public async Task Outbox_CadaOperacionEncolaEnLaMismaTransaccion_YUnaOperacionFallidaNoEncola()
    {
        var placa = PlacaAleatoria();
        var (conductorId, viajeId) = await DbAsync(async db =>
        {
            var c = new Conductor { Codigo = $"O{Random.Shared.Next(1_000_000, 9_999_999)}", NombreCompleto = "CONDUCTOR OUTBOX", Cedula = Random.Shared.Next(100_000_000, 999_999_999).ToString() };
            var v = new Vehiculo { Placa = placa };
            db.AddRange(c, v);
            await db.SaveChangesAsync();
            var viaje = new Viaje { ConductorId = c.Id, VehiculoId = v.Id, Origen = "A", Destino = "B", Cliente = "C", FechaInicio = new DateOnly(2026, 11, 1) };
            db.Viajes.Add(viaje);
            await db.SaveChangesAsync();
            return (c.Id, viaje.Id);
        });

        // Saldo inicial (servicio).
        await CuentaAsync(c => c.RegistrarSaldoInicialAsync(conductorId, 1_000m, new DateOnly(2026, 10, 31), "Saldo de partida", null));
        (await PendientesAsync(conductorId)).ShouldBe(1);

        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            // Aprobar sin planilla falla (422): no encola nada.
            (await admin.PostAsync($"/api/viajes/{viajeId}/aprobar")).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await PendientesAsync(conductorId)).ShouldBe(1);

            (await admin.PostAsync($"/api/viajes/{viajeId}/traslados", new { fecha = "2026-11-02", valor = 300_000m, medio = "Efectivo", nota = (string?)null }))
                .StatusCode.ShouldBe(HttpStatusCode.Created);
            (await PendientesAsync(conductorId)).ShouldBe(2);

            (await admin.PostAsync("/api/planillas", new
            {
                viajeId, origen = "A", destino = "B", fechaInicial = "2026-11-01", fechaFinal = "2026-11-03", flete = 1_000_000m, anticipo = 300_000m,
                gastos = new[] { new { concepto = "ACPM", valor = 310_000m } },
            })).StatusCode.ShouldBe(HttpStatusCode.Created);
            (await PendientesAsync(conductorId)).ShouldBe(3);

            (await admin.PostAsync($"/api/viajes/{viajeId}/aprobar")).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await PendientesAsync(conductorId)).ShouldBe(4);

            (await admin.PostAsync($"/api/viajes/{viajeId}/reabrir", new { motivo = "Corrección" })).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await PendientesAsync(conductorId)).ShouldBe(5);
        }

        await CuentaAsync(c => c.RegistrarAjusteAsync(conductorId, 500m, "Ajuste de prueba", null));
        (await PendientesAsync(conductorId)).ShouldBe(6);
        await CuentaAsync(c => c.RegistrarPagoAsync(conductorId, null, TipoPago.PagoEmpresa, 200m, new DateOnly(2026, 11, 20), null, "Transferencia", null, null));
        (await PendientesAsync(conductorId)).ShouldBe(7);
    }

    // ------------------------------------------------------------------ lo que se publica

    [Fact]
    public async Task Publicacion_NuncaEscribeAlertasNiSemaforo()
    {
        var e = await EscenarioAsync();
        // El soporte leído (18.700) contra lo que escribió el conductor deja una alerta; además, una roja a mano.
        await DbAsync(async db =>
        {
            db.AlertasViaje.Add(new AlertaViaje
            {
                ViajeId = e.ViajeId, SoporteId = e.SoporteId, Codigo = "A04", Clave = "A04:prueba", Nivel = NivelAlerta.Roja,
                Detalle = "Soporte duplicado de prueba.", ValoresHash = new string('a', 64), CreadaEn = DateTime.UtcNow, ActualizadaEn = DateTime.UtcNow,
            });
            await db.Viajes.Where(v => v.Id == e.ViajeId).ExecuteUpdateAsync(u => u.SetProperty(v => v.Semaforo, Semaforo.Rojo));
            return await db.SaveChangesAsync();
        });
        await CuentaAsync(c => c.RegistrarAjusteAsync(e.ConductorId, 1_000m, "Ajuste para publicar", null));
        var escriturasAntes = _sitio.Escrituras.Count;

        await CicloAsync();

        var viaje = _sitio.Campos(ListaSitio.Viajes, e.ViajeItem);
        viaje.GetValueOrDefault(CamposSp.Semaforo).ShouldBeNull(); // el campo de la lista queda vacío
        foreach (var escritura in _sitio.Escrituras.Skip(escriturasAntes))
        {
            escritura.Campos.Keys.ShouldNotContain(CamposSp.Semaforo);
            foreach (var valor in escritura.Campos.Values.OfType<string>())
            {
                valor.ShouldNotContain("Rojo");
                valor.ShouldNotContain("alerta", Case.Insensitive);
                valor.ShouldNotContain("duplicado", Case.Insensitive);
            }
        }
    }

    [Fact]
    public async Task Publicacion_EscribeViajeSoportePerfilYReporteDelConductor()
    {
        var e = await EscenarioAsync();
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            (await admin.PostAsync($"/api/viajes/{e.ViajeId}/traslados", new { fecha = "2026-11-02", valor = 500_000m, medio = "Transferencia", nota = (string?)null }))
                .StatusCode.ShouldBe(HttpStatusCode.Created);
        }
        await CuentaAsync(c => c.RegistrarAjusteAsync(e.ConductorId, 5_700m, "Ajuste de prueba", null));

        var resultado = await CicloAsync();

        resultado.Publicacion.ShouldNotBeNull();
        (await PendientesAsync(e.ConductorId)).ShouldBe(0);

        var viaje = _sitio.Campos(ListaSitio.Viajes, e.ViajeItem);
        viaje[CamposSp.IdSistema].ShouldBe((decimal)e.ViajeId);
        viaje[CamposSp.EstadoSistema].ShouldBe("Abierto");
        viaje[CamposSp.SaldoEstimado].ShouldBe(18_700m + 100_000m - 500_000m); // fase 3: soportes + 10 % del flete − traslados
        viaje[CamposSp.TrasladosResumen].ShouldBe("02/11/2026 · $500.000 · Transferencia");
        ((string)viaje[CamposSp.MensajeSistema]!).ShouldStartWith("Viaje abierto.");

        var soporte = _sitio.Campos(ListaSitio.Soportes, e.SoporteItem);
        soporte[CamposSp.IdSistema].ShouldBe((decimal)e.SoporteId);
        soporte[CamposSp.EstadoSistema].ShouldBe("Leido");
        soporte[CamposSp.ValorLeido].ShouldBe(18_700m);
        soporte[CamposSp.ProveedorLeido].ShouldBe("PEAJE DE PRUEBA · NIT 800197268-4");
        soporte[CamposSp.MotivoRechazo].ShouldBeNull();

        var perfil = _sitio.Campos(ListaSitio.Perfiles, e.PerfilItem);
        perfil[CamposSp.SaldoActual].ShouldBe(5_700m);
        perfil[CamposSp.SaldoTexto].ShouldBe("La empresa te debe $5.700");
        ((string)perfil[CamposSp.UltimosMovimientos]!).ShouldContain("Ajuste · +$5.700 · saldo: La empresa te debe $5.700");
        perfil[CamposSp.ActualizadoEn].ShouldNotBeNull();

        var reporte = _sitio.Campos(ListaSitio.Reportes, e.ReporteItem);
        reporte[CamposSp.EstadoSistema].ShouldBe("Pendiente");

        // Las escrituras propias vuelven en el delta y no cambian nada en el sistema.
        await CicloAsync();
        (await DbAsync(db => db.Soportes.Where(s => s.Id == e.SoporteId).Select(s => s.EditadoDespuesDeEnviar).SingleAsync())).ShouldBeFalse();
        (await PendientesAsync(e.ConductorId)).ShouldBe(0);
    }

    [Fact]
    public async Task Publicacion_NuncaEscribeDatosDeUnConductorEnElementosDeOtro()
    {
        var c01 = await EscenarioAsync();
        var c02 = await EscenarioAsync(fotoDe: "2");
        await CicloAsync(); // publica lo pendiente de los dos
        (await PendientesAsync(c01.ConductorId)).ShouldBe(0);
        (await PendientesAsync(c02.ConductorId)).ShouldBe(0);

        // Solo C01 tiene algo nuevo.
        await CuentaAsync(c => c.RegistrarAjusteAsync(c01.ConductorId, 12_345m, "Solo para C01", null));
        var antes = _sitio.Escrituras.Count;

        await CicloAsync();

        var nuevas = _sitio.Escrituras.Skip(antes).ToList();
        var deC01 = new HashSet<(ListaSitio, int)>
        {
            (ListaSitio.Perfiles, c01.PerfilItem), (ListaSitio.Viajes, c01.ViajeItem), (ListaSitio.Soportes, c01.SoporteItem), (ListaSitio.Reportes, c01.ReporteItem),
        };
        var deC02 = new HashSet<(ListaSitio, int)>
        {
            (ListaSitio.Perfiles, c02.PerfilItem), (ListaSitio.Viajes, c02.ViajeItem), (ListaSitio.Soportes, c02.SoporteItem), (ListaSitio.Reportes, c02.ReporteItem),
        };
        nuevas.ShouldNotBeEmpty();
        nuevas.ShouldAllBe(x => x.Lista == ListaSitio.Placas || deC01.Contains(new ValueTuple<ListaSitio, int>(x.Lista, x.Id)));
        nuevas.ShouldNotContain(x => deC02.Contains(new ValueTuple<ListaSitio, int>(x.Lista, x.Id)));
        // Cada elemento escrito es de C01 según SharePoint.
        nuevas.Where(x => x.Lista != ListaSitio.Placas).ShouldAllBe(x => _sitio.Autor(x.Lista, x.Id) == c01.Oid);

        _sitio.Campos(ListaSitio.Perfiles, c01.PerfilItem)[CamposSp.SaldoTexto].ShouldBe("La empresa te debe $12.345");
        _sitio.Campos(ListaSitio.Perfiles, c02.PerfilItem)[CamposSp.SaldoTexto].ShouldBe("Estás a paz y salvo");
        _sitio.Campos(ListaSitio.Viajes, c02.ViajeItem)[CamposSp.IdSistema].ShouldBe((decimal)c02.ViajeId);
    }

    [Fact]
    public async Task Publicacion_ConFalloTransitorio_NoMarcaYSeReintenta()
    {
        var e = await EscenarioAsync();
        await CicloAsync();
        await CuentaAsync(c => c.RegistrarAjusteAsync(e.ConductorId, 1_000m, "Ajuste", null));

        _sitio.FallarProximas(1_000, "ActualizarCampos", codigoHttp: 503);
        try
        {
            await CicloAsync();
        }
        finally
        {
            _sitio.FallarProximas(0);
        }
        (await PendientesAsync(e.ConductorId)).ShouldBe(1);

        await CicloAsync();
        (await PendientesAsync(e.ConductorId)).ShouldBe(0);
        _sitio.Campos(ListaSitio.Perfiles, e.PerfilItem)[CamposSp.SaldoActual].ShouldBe(1_000m);
    }

    [Fact]
    public async Task Publicacion_ErrorPermanenteEnUnElemento_SeAuditaYNoFrenaElResto()
    {
        var e = await EscenarioAsync();
        await CicloAsync();
        await CuentaAsync(c => c.RegistrarAjusteAsync(e.ConductorId, 2_000m, "Ajuste", null));
        await TrasladoAsync(e.ViajeId, 100_000m); // así el viaje cambia y es la primera escritura

        _sitio.FallarProximas(1, "ActualizarCampos", codigoHttp: 404); // la primera escritura (el viaje)
        await CicloAsync();

        (await PendientesAsync(e.ConductorId)).ShouldBe(0); // un 404 no se arregla reintentando
        _sitio.Campos(ListaSitio.Perfiles, e.PerfilItem)[CamposSp.SaldoActual].ShouldBe(2_000m);
        (await DbAsync(db => db.Auditoria.CountAsync(a => a.Accion == AccionesAuditoria.ErrorPublicacionSharePoint && a.EntidadId == e.ViajeItem.ToString())))
            .ShouldBeGreaterThanOrEqualTo(1);
    }

    private async Task TrasladoAsync(int viajeId, decimal valor)
    {
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            (await admin.PostAsync($"/api/viajes/{viajeId}/traslados", new { fecha = "2026-11-03", valor, medio = "Giro", nota = (string?)null }))
                .StatusCode.ShouldBe(HttpStatusCode.Created);
        }
    }

    private IReadOnlyList<(ListaSitio Lista, int Id, IReadOnlyDictionary<string, object?> Campos)> EscriturasDesde(int desde) =>
        _sitio.Escrituras.Skip(desde).Where(x => x.Lista != ListaSitio.Placas).ToList();

    // ------------------------------------------------------------------ solo lo que cambió

    [Fact]
    public async Task SinCambios_DosPublicacionesSeguidas_NoGeneranNingunaEscritura()
    {
        var e = await EscenarioAsync(); // ya publicó todo
        var antes = _sitio.Escrituras.Count;

        // Algo encola una publicación, pero nada de lo que ve el conductor cambió.
        await DbAsync(async db =>
        {
            Outbox.Encolar(db, e.ConductorId, "Prueba", DateTime.UtcNow);
            return await db.SaveChangesAsync();
        });
        await CicloAsync();
        await DbAsync(async db =>
        {
            Outbox.Encolar(db, e.ConductorId, "Prueba", DateTime.UtcNow);
            return await db.SaveChangesAsync();
        });
        var resultado = await CicloAsync();

        EscriturasDesde(antes).ShouldBeEmpty();
        resultado.Publicacion!.Escrituras.ShouldBe(0);
        (await PendientesAsync(e.ConductorId)).ShouldBe(0); // igual quedan marcadas
        // Ninguna versión nueva del backend en los elementos del conductor.
        (await _sitio.ListarVersionesAsync(ListaSitio.Soportes, e.SoporteItem)).First().ModificadoPor.ShouldBeNull();
    }

    [Fact]
    public async Task TrasladoNuevo_EscribeSoloElViajeAfectadoYElPerfil_ConLosCamposQueCambiaron()
    {
        var e = await EscenarioAsync();
        var antes = _sitio.Escrituras.Count;

        await TrasladoAsync(e.ViajeId, 250_000m);
        await CicloAsync();

        var nuevas = EscriturasDesde(antes);
        nuevas.Select(x => (x.Lista, x.Id)).ShouldBe([(ListaSitio.Viajes, e.ViajeItem), (ListaSitio.Perfiles, e.PerfilItem)]);
        nuevas[0].Campos.Keys.Order().ShouldBe([CamposSp.SaldoEstimado, CamposSp.TrasladosResumen]);
        nuevas[0].Campos[CamposSp.SaldoEstimado].ShouldBe(18_700m + 100_000m - 250_000m);
        nuevas[1].Campos.Keys.ShouldBe([CamposSp.ActualizadoEn]); // el saldo del perfil no cambió
        nuevas.ShouldNotContain(x => x.Lista == ListaSitio.Soportes || x.Lista == ListaSitio.Reportes);
    }

    [Fact]
    public async Task ViajeSaldadoHaceMasDe30Dias_NoSePublicaNiSusSoportes_YUnoRecienteSi()
    {
        var viejo = await EscenarioAsync();
        var reciente = await EscenarioAsync(fotoDe: "2");
        var ahora = DateTime.UtcNow;
        await DbAsync(db => db.Viajes.Where(v => v.Id == viejo.ViajeId).ExecuteUpdateAsync(u => u
            .SetProperty(v => v.Estado, EstadoViaje.Saldado).SetProperty(v => v.SaldadoEn, ahora.AddDays(-31))));
        await DbAsync(db => db.Viajes.Where(v => v.Id == reciente.ViajeId).ExecuteUpdateAsync(u => u
            .SetProperty(v => v.Estado, EstadoViaje.Saldado).SetProperty(v => v.SaldadoEn, ahora.AddDays(-10))));
        await DbAsync(db => db.Soportes.Where(s => s.Id == viejo.SoporteId || s.Id == reciente.SoporteId).ExecuteUpdateAsync(u => u
            .SetProperty(s => s.Estado, EstadoSoporte.Aceptado).SetProperty(s => s.ValorAceptado, 18_700m)));
        await DbAsync(async db =>
        {
            Outbox.Encolar(db, viejo.ConductorId, "Prueba", ahora);
            Outbox.Encolar(db, reciente.ConductorId, "Prueba", ahora);
            return await db.SaveChangesAsync();
        });
        var antes = _sitio.Escrituras.Count;

        await CicloAsync();

        var nuevas = EscriturasDesde(antes);
        nuevas.ShouldNotContain(x => (x.Lista == ListaSitio.Viajes && x.Id == viejo.ViajeItem) || (x.Lista == ListaSitio.Soportes && x.Id == viejo.SoporteItem));
        nuevas.ShouldContain(x => x.Lista == ListaSitio.Viajes && x.Id == reciente.ViajeItem);
        nuevas.ShouldContain(x => x.Lista == ListaSitio.Soportes && x.Id == reciente.SoporteItem);
        _sitio.Campos(ListaSitio.Viajes, reciente.ViajeItem)[CamposSp.EstadoSistema].ShouldBe("Saldado");
        _sitio.Campos(ListaSitio.Viajes, viejo.ViajeItem)[CamposSp.EstadoSistema].ShouldBe("Abierto"); // quedó como estaba
        (await PendientesAsync(viejo.ConductorId)).ShouldBe(0);
    }

    // ------------------------------------------------------------------ Placas

    [Fact]
    public async Task Placas_SeCreanLasActivasQueFaltan_YNuncaSeBorra()
    {
        var activa = PlacaAleatoria();
        var inactiva = PlacaAleatoria();
        var vehiculoId = await DbAsync(async db =>
        {
            var v = new Vehiculo { Placa = activa };
            db.Vehiculos.AddRange(v, new Vehiculo { Placa = inactiva, Activo = false });
            await db.SaveChangesAsync();
            return v.Id;
        });

        await CicloAsync();
        await CicloAsync();

        var placas = await _sitio.ListarPlacasAsync();
        placas.ShouldContainKey(activa);
        placas.ShouldNotContainKey(inactiva);
        placas.ShouldContainKey("FKP217"); // las sembradas también
        _sitio.Escrituras.Count(x => x.Lista == ListaSitio.Placas && Equals(x.Campos[CamposSp.Titulo], activa)).ShouldBe(1); // sin duplicar

        // Si el vehículo se desactiva, su placa no se borra de la lista.
        await DbAsync(db => db.Vehiculos.Where(v => v.Id == vehiculoId).ExecuteUpdateAsync(u => u.SetProperty(v => v.Activo, false)));
        await CicloAsync();
        (await _sitio.ListarPlacasAsync()).ShouldContainKey(activa);
    }
}
