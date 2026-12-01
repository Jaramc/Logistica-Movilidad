using System.Net;
using LogisticaBackend.Auth;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Services;
using LogisticaBackend.Tests.Integracion.Infraestructura;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SoporteViaje = LogisticaBackend.Domain.Entities.Soporte;

namespace LogisticaBackend.Tests.Integracion;

/// <summary>Fase 3, bloque 1: modo de liquidación, conciliación y justificaciones sin soporte.</summary>
[Collection(ColeccionIntegracion.Nombre)]
public class ConciliacionIntegracionTests
{
    private readonly FabricaApi _fabrica;

    public ConciliacionIntegracionTests(PostgresFixture postgres) => _fabrica = Fabricas.Principal(postgres);

    private static string CedulaPrueba() => Random.Shared.Next(100_000_000, 999_999_999).ToString();
    private static string CodigoPrueba() => "C" + Guid.NewGuid().ToString("N")[..9].ToUpperInvariant();
    private static int _siguientePlaca = Random.Shared.Next(0, 900);
    private static string PlacaPrueba() => "KCJ" + (Interlocked.Increment(ref _siguientePlaca) % 900 + 100);
    private static int _siguienteSpItem = Random.Shared.Next(1_000_000, 2_000_000);

    /// <summary>
    /// El caso de junio: flete 6.976.800 (porcentaje 697.680 → 697.600, a la centena hacia abajo),
    /// planilla con 2.869.200 de gastos, soportes aceptados por 2.121.600 (a PARQUEO le faltan 50.000)
    /// y traslados por 2.800.000. Además, un peaje leído sin revisar (18.700) y un recibo rechazado.
    /// </summary>
    private async Task<int> SembrarJunioAsync(ModoLiquidacion modo, EstadoRevision revisionPlanilla = EstadoRevision.Aprobado)
    {
        var cedula = CedulaPrueba();
        var placa = PlacaPrueba();
        return await Sembrador.EnScopeAsync(_fabrica, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var conductor = new Conductor { Codigo = CodigoPrueba(), NombreCompleto = "CONDUCTOR PRUEBA CONCILIACION", Cedula = cedula };
            var vehiculo = new Vehiculo { Placa = placa, Tipo = "Tractomula" };
            var viaje = new Viaje
            {
                Conductor = conductor, Vehiculo = vehiculo, Origen = "BOGOTA", Destino = "MEDELLIN", Cliente = "CLIENTE PRUEBA",
                Flete = 6_976_800m, FechaInicio = new DateOnly(2026, 6, 13), ModoLiquidacion = modo,
                SpItemId = modo == ModoLiquidacion.Soportes ? Interlocked.Increment(ref _siguienteSpItem) : null,
            };
            viaje.Traslados.Add(new Traslado { Fecha = new DateOnly(2026, 6, 13), Valor = 1_500_000m, Medio = MedioTraslado.Transferencia });
            viaje.Traslados.Add(new Traslado { Fecha = new DateOnly(2026, 6, 15), Valor = 1_300_000m, Medio = MedioTraslado.Transferencia });
            db.Viajes.Add(viaje);
            await db.SaveChangesAsync();

            var planilla = new PlanillaViaje
            {
                ViajeId = viaje.Id, Placa = placa, Conductor = "CONDUCTOR PRUEBA CONCILIACION", Origen = "BOGOTA", Destino = "MEDELLIN",
                FechaInicial = new DateOnly(2026, 6, 13), FechaFinal = new DateOnly(2026, 6, 19),
                Flete = 6_976_800m, Anticipo = 2_800_000m, TotalGastos = 2_869_200m, TotalGastosDeclarado = 2_869_200m,
                SaldoNuevoDeclarado = 69_200m, EstadoRevision = revisionPlanilla,
            };
            var orden = 0;
            foreach (var (categoria, valor) in new[] { ("PORCENTAJE", 697_600m), ("PEAJES", 400_000m), ("ACPM", 1_500_000m), ("PARQUEO", 271_600m) })
                planilla.Gastos.Add(new GastoDetalle { Concepto = categoria, ConceptoCanonico = categoria, Valor = valor, Orden = ++orden });
            db.Planillas.Add(planilla);

            foreach (var (categoria, valor) in new[] { ("PEAJES", 250_000m), ("PEAJES", 150_000m), ("ACPM", 1_500_000m), ("PARQUEO", 221_600m) })
            {
                db.Soportes.Add(new SoporteViaje
                {
                    ViajeId = viaje.Id, SpItemId = Interlocked.Increment(ref _siguienteSpItem), Tipo = TipoSoporte.FacturaElectronica,
                    ValorConductor = valor, CategoriaConductor = categoria, Estado = EstadoSoporte.Aceptado, ValorAceptado = valor,
                });
            }
            // Un soporte rechazado y uno sin revisar no cuentan.
            db.Soportes.Add(new SoporteViaje
            {
                ViajeId = viaje.Id, SpItemId = Interlocked.Increment(ref _siguienteSpItem), Tipo = TipoSoporte.ReciboInformal,
                ValorConductor = 90_000m, CategoriaConductor = "PARQUEO", Estado = EstadoSoporte.Rechazado, MotivoRechazo = "No corresponde.",
            });
            db.Soportes.Add(new SoporteViaje
            {
                ViajeId = viaje.Id, SpItemId = Interlocked.Increment(ref _siguienteSpItem), Tipo = TipoSoporte.TiquetePeaje,
                ValorConductor = 18_700m, CategoriaConductor = "PEAJES", Estado = EstadoSoporte.Leido, ValorLeido = 18_700m,
            });
            await db.SaveChangesAsync();
            return viaje.Id;
        });
    }

    private Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> consulta) =>
        Sembrador.EnScopeAsync(_fabrica, sp => consulta(sp.GetRequiredService<AppDbContext>()));

    private static object Justificacion(decimal valor, string categoria = "PARQUEO") =>
        new { categoria, valor, texto = "Parqueadero sin factura en la vía; confirmado por llamada." };

    [Fact]
    public async Task ModoSoportes_SinJustificacion_ConciliaYApruebaCon19200()
    {
        var viajeId = await SembrarJunioAsync(ModoLiquidacion.Soportes);
        // Junio queda con alertas (A01, A02, A03): un Administrador las decide y aprueba en rojo (bloque 3).
        var (cliente, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (cliente)
        {
            var conciliacion = await (await cliente.GetAsync($"/api/viajes/{viajeId}/conciliacion")).JsonAsync();
            conciliacion.GetProperty("modoLiquidacion").GetString().ShouldBe("Soportes");
            conciliacion.GetProperty("totalDeclarado").GetDecimal().ShouldBe(2_869_200m);
            conciliacion.GetProperty("totalSoportado").GetDecimal().ShouldBe(2_121_600m);
            conciliacion.GetProperty("porcentaje").GetDecimal().ShouldBe(697_600m);
            conciliacion.GetProperty("calculado").GetDecimal().ShouldBe(2_819_200m);
            conciliacion.GetProperty("totalTraslados").GetDecimal().ShouldBe(2_800_000m);
            conciliacion.GetProperty("saldoViajeCalculado").GetDecimal().ShouldBe(19_200m);
            conciliacion.GetProperty("totalGastosEscrito").GetDecimal().ShouldBe(2_869_200m);
            conciliacion.GetProperty("saldoNuevoDeclarado").GetDecimal().ShouldBe(69_200m);
            var parqueo = conciliacion.GetProperty("categorias").EnumerateArray().Single(c => c.GetProperty("categoria").GetString() == "PARQUEO");
            parqueo.GetProperty("porJustificar").GetDecimal().ShouldBe(50_000m);

            var aprobar = await AprobacionPruebas.AprobarAsync(cliente, viajeId, _fabrica);
            aprobar.StatusCode.ShouldBe(HttpStatusCode.OK, await aprobar.Content.ReadAsStringAsync());
            (await aprobar.JsonAsync()).GetProperty("viaje").GetProperty("saldoViaje").GetDecimal().ShouldBe(19_200m);
        }

        var cierre = await DbAsync(db => db.MovimientosSaldo.SingleAsync(m => m.ViajeId == viajeId && m.Tipo == TipoMovimientoSaldo.CierreViaje));
        cierre.Valor.ShouldBe(19_200m);
    }

    [Fact]
    public async Task ModoSoportes_ConJustificacionDe50000_ApruebaCon69200()
    {
        var viajeId = await SembrarJunioAsync(ModoLiquidacion.Soportes);
        var (cliente, usuario) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (cliente)
        {
            var creada = await cliente.PostAsync($"/api/viajes/{viajeId}/justificaciones", Justificacion(50_000m));
            creada.StatusCode.ShouldBe(HttpStatusCode.Created, await creada.Content.ReadAsStringAsync());
            var conciliacion = await creada.JsonAsync();
            conciliacion.GetProperty("totalJustificado").GetDecimal().ShouldBe(50_000m);
            conciliacion.GetProperty("saldoViajeCalculado").GetDecimal().ShouldBe(69_200m);
            var justificacion = conciliacion.GetProperty("justificaciones").EnumerateArray().Single();
            justificacion.GetProperty("vigente").GetBoolean().ShouldBeTrue();
            justificacion.GetProperty("creadaPorUsuarioId").GetGuid().ShouldBe(usuario.Id);

            var aprobar = await cliente.PostAsync($"/api/viajes/{viajeId}/aprobar");
            aprobar.StatusCode.ShouldBe(HttpStatusCode.OK, await aprobar.Content.ReadAsStringAsync());
            (await aprobar.JsonAsync()).GetProperty("viaje").GetProperty("saldoViaje").GetDecimal().ShouldBe(69_200m);
        }

        (await DbAsync(db => db.MovimientosSaldo.SingleAsync(m => m.ViajeId == viajeId && m.Tipo == TipoMovimientoSaldo.CierreViaje)))
            .Valor.ShouldBe(69_200m);
        (await DbAsync(db => db.Auditoria.CountAsync(a => a.Accion == AccionesAuditoria.JustificacionRegistrada && a.EntidadId == viajeId.ToString())))
            .ShouldBe(1);
    }

    [Fact]
    public async Task Justificacion_MayorQueLaDiferencia_422()
    {
        var viajeId = await SembrarJunioAsync(ModoLiquidacion.Soportes);
        var (cliente, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (cliente)
        {
            (await cliente.PostAsync($"/api/viajes/{viajeId}/justificaciones", Justificacion(50_001m))).StatusCode
                .ShouldBe(HttpStatusCode.UnprocessableEntity);
            // ACPM no tiene diferencia.
            (await cliente.PostAsync($"/api/viajes/{viajeId}/justificaciones", Justificacion(1_000m, "ACPM"))).StatusCode
                .ShouldBe(HttpStatusCode.UnprocessableEntity);

            // Dos de 30.000 no caben en 50.000: la segunda pasa del tope que dejó la primera.
            (await cliente.PostAsync($"/api/viajes/{viajeId}/justificaciones", Justificacion(30_000m))).StatusCode
                .ShouldBe(HttpStatusCode.Created);
            (await cliente.PostAsync($"/api/viajes/{viajeId}/justificaciones", Justificacion(30_000m))).StatusCode
                .ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await cliente.PostAsync($"/api/viajes/{viajeId}/justificaciones", Justificacion(20_000m))).StatusCode
                .ShouldBe(HttpStatusCode.Created);
        }

        (await DbAsync(db => db.JustificacionesSinSoporte.Where(j => j.ViajeId == viajeId).SumAsync(j => j.Valor))).ShouldBe(50_000m);
    }

    [Theory]
    [InlineData("PARQUEO", 0)]
    [InlineData("PARQUEO", -5_000)]
    [InlineData("NO_EXISTE", 1_000)]
    public async Task Justificacion_DatosInvalidos_422(string categoria, decimal valor)
    {
        var viajeId = await SembrarJunioAsync(ModoLiquidacion.Soportes);
        var (cliente, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (cliente)
        {
            (await cliente.PostAsync($"/api/viajes/{viajeId}/justificaciones", Justificacion(valor, categoria))).StatusCode
                .ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await cliente.PostAsync($"/api/viajes/{viajeId}/justificaciones", new { categoria = "PARQUEO", valor = 1_000m, texto = " " })).StatusCode
                .ShouldBe(HttpStatusCode.UnprocessableEntity);
        }
    }

    [Fact]
    public async Task Justificacion_RolConsulta_403()
    {
        var viajeId = await SembrarJunioAsync(ModoLiquidacion.Soportes);
        var (cliente, _) = await Sembrador.SesionAsync(_fabrica, Roles.Consulta);
        using (cliente)
        {
            (await cliente.GetAsync($"/api/viajes/{viajeId}/conciliacion")).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await cliente.PostAsync($"/api/viajes/{viajeId}/justificaciones", Justificacion(1_000m))).StatusCode
                .ShouldBe(HttpStatusCode.Forbidden);
        }
    }

    [Fact]
    public async Task Anular_DejaDeContarSeAuditaYNoSeBorra()
    {
        var viajeId = await SembrarJunioAsync(ModoLiquidacion.Soportes);
        var (cliente, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        int justificacionId;
        using (cliente)
        {
            var creada = await (await cliente.PostAsync($"/api/viajes/{viajeId}/justificaciones", Justificacion(50_000m))).JsonAsync();
            justificacionId = creada.GetProperty("justificaciones").EnumerateArray().Single().GetProperty("id").GetInt32();

            (await cliente.PostAsync($"/api/viajes/{viajeId}/justificaciones/{justificacionId}/anular", new { motivo = " " })).StatusCode
                .ShouldBe(HttpStatusCode.UnprocessableEntity);

            var anulada = await cliente.PostAsync($"/api/viajes/{viajeId}/justificaciones/{justificacionId}/anular", new { motivo = "Apareció la factura." });
            anulada.StatusCode.ShouldBe(HttpStatusCode.OK, await anulada.Content.ReadAsStringAsync());
            var conciliacion = await anulada.JsonAsync();
            conciliacion.GetProperty("totalJustificado").GetDecimal().ShouldBe(0m);
            conciliacion.GetProperty("saldoViajeCalculado").GetDecimal().ShouldBe(19_200m);
            var j = conciliacion.GetProperty("justificaciones").EnumerateArray().Single();
            j.GetProperty("vigente").GetBoolean().ShouldBeFalse();
            j.GetProperty("motivoAnulacion").GetString().ShouldBe("Apareció la factura.");

            (await cliente.PostAsync($"/api/viajes/{viajeId}/justificaciones/{justificacionId}/anular", new { motivo = "Otra vez." })).StatusCode
                .ShouldBe(HttpStatusCode.Conflict);
            (await cliente.PostAsync($"/api/viajes/{viajeId}/justificaciones/999999/anular", new { motivo = "No existe." })).StatusCode
                .ShouldBe(HttpStatusCode.NotFound);

            // Libera el tope: se puede volver a justificar.
            (await cliente.PostAsync($"/api/viajes/{viajeId}/justificaciones", Justificacion(50_000m))).StatusCode
                .ShouldBe(HttpStatusCode.Created);
        }

        (await DbAsync(db => db.Auditoria.CountAsync(a => a.Accion == AccionesAuditoria.JustificacionAnulada && a.EntidadId == viajeId.ToString())))
            .ShouldBe(1);
        var sql = $"DELETE FROM justificaciones_sin_soporte WHERE id = {justificacionId}";
        var error = await Should.ThrowAsync<Npgsql.PostgresException>(() => DbAsync(db => db.Database.ExecuteSqlRawAsync(sql)));
        error.Message.ShouldContain("no se borran");
    }

    [Fact]
    public async Task Justificacion_ViajeAprobado_409()
    {
        var viajeId = await SembrarJunioAsync(ModoLiquidacion.Soportes);
        var (cliente, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (cliente)
        {
            await AprobacionPruebas.AprobarOkAsync(cliente, viajeId, _fabrica);
            (await cliente.PostAsync($"/api/viajes/{viajeId}/justificaciones", Justificacion(1_000m))).StatusCode
                .ShouldBe(HttpStatusCode.Conflict);
        }
    }

    [Fact]
    public async Task ModoPlanilla_SinCambios_SaldoDeLaPlanillaYSinJustificaciones()
    {
        var viajeId = await SembrarJunioAsync(ModoLiquidacion.Planilla);
        var (cliente, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (cliente)
        {
            (await cliente.PostAsync($"/api/viajes/{viajeId}/justificaciones", Justificacion(1_000m))).StatusCode
                .ShouldBe(HttpStatusCode.UnprocessableEntity);

            var detalle = await (await cliente.GetAsync($"/api/viajes/{viajeId}")).JsonAsync();
            detalle.GetProperty("modoLiquidacion").GetString().ShouldBe("Planilla");

            var aprobar = await cliente.PostAsync($"/api/viajes/{viajeId}/aprobar");
            aprobar.StatusCode.ShouldBe(HttpStatusCode.OK, await aprobar.Content.ReadAsStringAsync());
            // TotalGastos de la planilla − traslados, aunque haya soportes aceptados por menos.
            (await aprobar.JsonAsync()).GetProperty("viaje").GetProperty("saldoViaje").GetDecimal().ShouldBe(69_200m);
        }
    }

    [Fact]
    public async Task ModoSoportes_PlanillaSinRevisar_SigueEn422()
    {
        var viajeId = await SembrarJunioAsync(ModoLiquidacion.Soportes, EstadoRevision.Pendiente);
        var (cliente, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (cliente)
        {
            var aprobar = await cliente.PostAsync($"/api/viajes/{viajeId}/aprobar");
            aprobar.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await aprobar.Content.ReadAsStringAsync()).ShouldContain("no ha sido revisada");
        }
    }

    [Fact]
    public async Task SaldoEstimado_MismaConciliacionContandoLosLeidos()
    {
        var viajeId = await SembrarJunioAsync(ModoLiquidacion.Soportes);
        var (cierre, estimado) = await Sembrador.EnScopeAsync(_fabrica, async sp =>
        {
            var conciliacion = sp.GetRequiredService<IConciliacionService>();
            return (await conciliacion.CalcularAsync(viajeId, 6_976_800m), await conciliacion.CalcularEstimadoAsync(viajeId, 6_976_800m));
        });

        cierre.SaldoViajeCalculado.ShouldBe(19_200m);
        estimado.SaldoViajeCalculado.ShouldBe(19_200m + 18_700m); // el peaje leído cuenta en el estimado, no en el cierre
        estimado.Porcentaje.ShouldBe(697_600m);
    }

    private async Task<(int SoporteId, uint Version)> SoporteLeidoAsync(int viajeId, string categoriaConductor, decimal valor) =>
        await Sembrador.EnScopeAsync(_fabrica, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var s = new SoporteViaje
            {
                ViajeId = viajeId, SpItemId = Interlocked.Increment(ref _siguienteSpItem), Tipo = TipoSoporte.FacturaElectronica,
                ValorConductor = valor, CategoriaConductor = categoriaConductor, Estado = EstadoSoporte.Leido, ValorLeido = valor,
            };
            db.Soportes.Add(s);
            await db.SaveChangesAsync();
            return (s.Id, s.Version);
        });

    [Fact]
    public async Task AceptarSoporte_ConCategoriaCorregida_LaConciliacionUsaLaCorregidaYSeAudita()
    {
        var viajeId = await SembrarJunioAsync(ModoLiquidacion.Soportes);
        // El conductor eligió ACPM, pero es el parqueadero que faltaba.
        var (soporteId, version) = await SoporteLeidoAsync(viajeId, "ACPM", 50_000m);
        var (cliente, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (cliente)
        {
            var aceptado = await cliente.PostAsync($"/api/soportes/{soporteId}/aceptar", new { version, categoria = "parqueo" });
            aceptado.StatusCode.ShouldBe(HttpStatusCode.OK, await aceptado.Content.ReadAsStringAsync());
            var dto = await aceptado.JsonAsync();
            dto.GetProperty("categoriaConductor").GetString().ShouldBe("ACPM");
            dto.GetProperty("categoriaCorregida").GetString().ShouldBe("PARQUEO");

            var conciliacion = await (await cliente.GetAsync($"/api/viajes/{viajeId}/conciliacion")).JsonAsync();
            var categorias = conciliacion.GetProperty("categorias").EnumerateArray().ToDictionary(c => c.GetProperty("categoria").GetString()!);
            categorias["PARQUEO"].GetProperty("soportado").GetDecimal().ShouldBe(271_600m);
            categorias["PARQUEO"].GetProperty("porJustificar").GetDecimal().ShouldBe(0m);
            categorias["ACPM"].GetProperty("soportado").GetDecimal().ShouldBe(1_500_000m);
            conciliacion.GetProperty("saldoViajeCalculado").GetDecimal().ShouldBe(69_200m);
        }

        var guardado = await DbAsync(db => db.Soportes.AsNoTracking().SingleAsync(s => s.Id == soporteId));
        guardado.CategoriaConductor.ShouldBe("ACPM");
        guardado.CategoriaCorregida.ShouldBe("PARQUEO");
        var auditoria = await DbAsync(db => db.Auditoria.AsNoTracking()
            .SingleAsync(a => a.Accion == AccionesAuditoria.SoporteAceptado && a.EntidadId == soporteId.ToString()));
        auditoria.Detalle!.ShouldContain("\"categoriaConductor\": \"ACPM\"");
        auditoria.Detalle!.ShouldContain("\"categoriaCorregida\": \"PARQUEO\"");
    }

    [Fact]
    public async Task AceptarSoporte_CategoriaIgualALaDelConductorOInvalida()
    {
        var viajeId = await SembrarJunioAsync(ModoLiquidacion.Soportes);
        var (soporteId, version) = await SoporteLeidoAsync(viajeId, "Peajes", 9_000m);
        var (cliente, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (cliente)
        {
            (await cliente.PostAsync($"/api/soportes/{soporteId}/aceptar", new { version, categoria = "NO_EXISTE" })).StatusCode
                .ShouldBe(HttpStatusCode.UnprocessableEntity);

            var aceptado = await cliente.PostAsync($"/api/soportes/{soporteId}/aceptar", new { version, categoria = "PEAJES" });
            aceptado.StatusCode.ShouldBe(HttpStatusCode.OK, await aceptado.Content.ReadAsStringAsync());
            (await aceptado.JsonAsync()).GetProperty("categoriaCorregida").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
        }

        (await DbAsync(db => db.Soportes.AsNoTracking().SingleAsync(s => s.Id == soporteId))).CategoriaCorregida.ShouldBeNull();
    }

    [Fact]
    public async Task ViajeAbiertoDesdeElPanel_QuedaEnModoPlanilla()
    {
        var cedula = CedulaPrueba();
        var placa = PlacaPrueba();
        var (conductorId, vehiculoId) = await Sembrador.EnScopeAsync(_fabrica, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var c = new Conductor { Codigo = CodigoPrueba(), NombreCompleto = "CONDUCTOR PRUEBA PANEL", Cedula = cedula };
            var v = new Vehiculo { Placa = placa, Tipo = "Tractomula" };
            db.AddRange(c, v);
            await db.SaveChangesAsync();
            return (c.Id, v.Id);
        });
        var (cliente, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (cliente)
        {
            var abierto = await cliente.PostAsync("/api/viajes", new
            {
                conductorId, vehiculoId, origen = "BOGOTA", destino = "CALI", cliente = "CLIENTE PRUEBA", flete = 1_000_000m, fechaInicio = "2026-06-13",
            });
            abierto.StatusCode.ShouldBe(HttpStatusCode.Created, await abierto.Content.ReadAsStringAsync());
            (await abierto.JsonAsync()).GetProperty("modoLiquidacion").GetString().ShouldBe("Planilla");
        }
    }
}
