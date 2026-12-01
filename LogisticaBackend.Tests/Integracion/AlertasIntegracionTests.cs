using System.Net;
using LogisticaBackend.Auth;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Domain.Services;
using LogisticaBackend.Services;
using LogisticaBackend.Tests.Integracion.Infraestructura;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SoporteViaje = LogisticaBackend.Domain.Entities.Soporte;

namespace LogisticaBackend.Tests.Integracion;

/// <summary>Fase 3, bloque 2 (a): reevaluador de alertas (ciclo de vida, idempotencia) y sus enganches.</summary>
[Collection(ColeccionIntegracion.Nombre)]
public class AlertasIntegracionTests
{
    private readonly FabricaApi _fabrica;

    public AlertasIntegracionTests(PostgresFixture postgres) => _fabrica = Fabricas.Principal(postgres);

    private static string CedulaPrueba() => Random.Shared.Next(100_000_000, 999_999_999).ToString();
    private static string CodigoPrueba() => "C" + Guid.NewGuid().ToString("N")[..9].ToUpperInvariant();
    private static int _siguientePlaca = Random.Shared.Next(0, 900);
    private static string PlacaPrueba() => "ALR" + (Interlocked.Increment(ref _siguientePlaca) % 900 + 100);
    private static int _siguienteSpItem = Random.Shared.Next(3_000_000, 4_000_000);

    /// <summary>
    /// Junio en modo Soportes, sin pasar por los enganches: a PARQUEO le faltan 50.000 (A01 amarilla),
    /// la planilla escribe 2.869.200 y los soportes más el porcentaje suman 2.819.200 (A02 roja) y el
    /// saldo nuevo escrito es 69.200 contra 19.200 calculado (A03 roja).
    /// </summary>
    private async Task<int> SembrarAsync(ModoLiquidacion modo = ModoLiquidacion.Soportes)
    {
        var cedula = CedulaPrueba();
        var placa = PlacaPrueba();
        return await Sembrador.EnScopeAsync(_fabrica, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var viaje = new Viaje
            {
                Conductor = new Conductor { Codigo = CodigoPrueba(), NombreCompleto = "CONDUCTOR PRUEBA ALERTAS", Cedula = cedula },
                Vehiculo = new Vehiculo { Placa = placa, Tipo = "Tractomula" },
                Origen = "BOGOTA", Destino = "MEDELLIN", Cliente = "CLIENTE PRUEBA", Flete = 6_976_800m,
                FechaInicio = new DateOnly(2026, 6, 13), FechaFin = new DateOnly(2026, 6, 19), ModoLiquidacion = modo,
                SpItemId = modo == ModoLiquidacion.Soportes ? Interlocked.Increment(ref _siguienteSpItem) : null,
            };
            viaje.Traslados.Add(new Traslado { Fecha = new DateOnly(2026, 6, 13), Valor = 2_800_000m, Medio = MedioTraslado.Transferencia });
            db.Viajes.Add(viaje);
            await db.SaveChangesAsync();

            var planilla = new PlanillaViaje
            {
                ViajeId = viaje.Id, Placa = placa, Conductor = "CONDUCTOR PRUEBA ALERTAS", FechaInicial = new DateOnly(2026, 6, 13),
                FechaFinal = new DateOnly(2026, 6, 19), Flete = 6_976_800m, Anticipo = 2_800_000m, TotalGastos = 2_869_200m,
                TotalGastosDeclarado = 2_869_200m, SaldoNuevoDeclarado = 69_200m, EstadoRevision = EstadoRevision.Aprobado,
            };
            var orden = 0;
            foreach (var (c, v) in new[] { ("PORCENTAJE", 697_600m), ("PEAJES", 400_000m), ("ACPM", 1_500_000m), ("PARQUEO", 271_600m) })
                planilla.Gastos.Add(new GastoDetalle { Concepto = c, ConceptoCanonico = c, Valor = v, Orden = ++orden });
            db.Planillas.Add(planilla);
            foreach (var (c, v) in new[] { ("PEAJES", 400_000m), ("ACPM", 1_500_000m), ("PARQUEO", 221_600m) })
                db.Soportes.Add(Soporte(viaje.Id, c, v, EstadoSoporte.Aceptado));
            await db.SaveChangesAsync();
            return viaje.Id;
        });
    }

    private static SoporteViaje Soporte(int viajeId, string categoria, decimal valor, EstadoSoporte estado) => new()
    {
        ViajeId = viajeId, SpItemId = Interlocked.Increment(ref _siguienteSpItem), Tipo = TipoSoporte.FacturaElectronica,
        ValorConductor = valor, CategoriaConductor = categoria, Estado = estado, ValorLeido = valor,
        ValorAceptado = estado == EstadoSoporte.Aceptado ? valor : null,
    };

    private Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> consulta) =>
        Sembrador.EnScopeAsync(_fabrica, sp => consulta(sp.GetRequiredService<AppDbContext>()));

    /// <summary>Reevalúa en una transacción propia, como lo hacen los enganches.</summary>
    private Task<IReadOnlyList<CambioAlerta>> ReevaluarAsync(int viajeId, bool confirmar = true) => Sembrador.EnScopeAsync(_fabrica, async sp =>
    {
        var db = sp.GetRequiredService<AppDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync();
        var cambios = await sp.GetRequiredService<IReevaluadorAlertas>().ReevaluarAsync(viajeId);
        if (confirmar) await tx.CommitAsync();
        return cambios;
    });

    private async Task<Semaforo> SemaforoAsync(int viajeId) =>
        SemaforoViaje.Calcular((await AlertasAsync(viajeId)).Select(a => (a.Nivel, a.Estado)));

    private Task<List<AlertaViaje>> AlertasAsync(int viajeId) =>
        DbAsync(db => db.AlertasViaje.AsNoTracking().Where(a => a.ViajeId == viajeId).OrderBy(a => a.Clave).ToListAsync());

    private Task<AlertaViaje> AlertaAsync(int viajeId, string clave) =>
        DbAsync(db => db.AlertasViaje.AsNoTracking().SingleAsync(a => a.ViajeId == viajeId && a.Clave == clave));

    private Task DecidirAsync(int viajeId, string clave, EstadoAlerta estado) => DbAsync(db =>
        db.AlertasViaje.Where(a => a.ViajeId == viajeId && a.Clave == clave).ExecuteUpdateAsync(u => u
            .SetProperty(a => a.Estado, estado).SetProperty(a => a.DecididaEn, DateTime.UtcNow).SetProperty(a => a.Comentario, "Revisado.")));

    private Task<int> AuditoriasAsync(string accion, long alertaId) =>
        DbAsync(db => db.Auditoria.CountAsync(a => a.Accion == accion && a.EntidadId == alertaId.ToString()));

    private static object Justificacion(decimal valor) =>
        new { categoria = "PARQUEO", valor, texto = "Parqueadero sin factura; confirmado por llamada." };

    [Fact]
    public async Task Reevaluar_CreaLasAlertasVigentesAbiertas()
    {
        var viajeId = await SembrarAsync();
        await ReevaluarAsync(viajeId);

        var alertas = await AlertasAsync(viajeId);
        alertas.Select(a => a.Clave).ShouldBe(["A01:PARQUEO", "A02", "A03"]);
        alertas.ShouldAllBe(a => a.Estado == EstadoAlerta.Abierta && a.ValoresHash.Length == 64);
        alertas.Single(a => a.Codigo == "A01").Nivel.ShouldBe(NivelAlerta.Amarilla); // 50.000 no pasa del umbral
        alertas.Single(a => a.Codigo == "A02").Nivel.ShouldBe(NivelAlerta.Roja);
        alertas.Single(a => a.Codigo == "A03").Nivel.ShouldBe(NivelAlerta.Roja);
    }

    [Fact]
    public async Task Reevaluar_DosVeces_EsIdempotente()
    {
        var viajeId = await SembrarAsync();
        await ReevaluarAsync(viajeId);
        var antes = await AlertasAsync(viajeId);

        (await ReevaluarAsync(viajeId)).ShouldBeEmpty();

        var despues = await AlertasAsync(viajeId);
        despues.Select(a => (a.Id, a.Clave, a.Estado, a.ValoresHash, a.Version, a.ActualizadaEn))
            .ShouldBe(antes.Select(a => (a.Id, a.Clave, a.Estado, a.ValoresHash, a.Version, a.ActualizadaEn)));
    }

    [Fact]
    public async Task DecididaConLosMismosValores_ConservaLaDecision()
    {
        var viajeId = await SembrarAsync();
        await ReevaluarAsync(viajeId);
        await DecidirAsync(viajeId, "A02", EstadoAlerta.Aceptada);

        // Un traslado nuevo cambia el saldo (A03) pero no el total escrito ni lo soportado (A02).
        var (cliente, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (cliente)
        {
            (await cliente.PostAsync($"/api/viajes/{viajeId}/traslados", new { fecha = "2026-06-15", valor = 10_000m, medio = "Transferencia" }))
                .StatusCode.ShouldBe(HttpStatusCode.Created);
        }

        var a02 = await AlertaAsync(viajeId, "A02");
        a02.Estado.ShouldBe(EstadoAlerta.Aceptada);
        a02.Comentario.ShouldBe("Revisado.");
        (await AlertaAsync(viajeId, "A03")).Detalle.ShouldContain("$9.200"); // 19.200 − 10.000
    }

    [Fact]
    public async Task DecididaConOtrosValores_VuelveAAbiertaYSeAudita()
    {
        var viajeId = await SembrarAsync();
        await ReevaluarAsync(viajeId);
        await DecidirAsync(viajeId, "A01:PARQUEO", EstadoAlerta.Aceptada);
        var antes = await AlertaAsync(viajeId, "A01:PARQUEO");

        var (cliente, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (cliente)
        {
            (await cliente.PostAsync($"/api/viajes/{viajeId}/justificaciones", Justificacion(20_000m))).StatusCode.ShouldBe(HttpStatusCode.Created);
        }

        var a01 = await AlertaAsync(viajeId, "A01:PARQUEO");
        a01.Id.ShouldBe(antes.Id);
        a01.Estado.ShouldBe(EstadoAlerta.Abierta);
        a01.DecididaEn.ShouldBeNull();
        a01.Comentario.ShouldBeNull();
        a01.ValoresHash.ShouldNotBe(antes.ValoresHash);
        a01.Detalle.ShouldContain("Faltan $30.000");
        (await AuditoriasAsync(AccionesAuditoria.AlertaReabierta, a01.Id)).ShouldBe(1);
    }

    [Fact]
    public async Task ClaveQueDesaparece_AbiertaSeResuelveSolaYReapareceAbierta()
    {
        var viajeId = await SembrarAsync();
        await ReevaluarAsync(viajeId);
        var a01 = await AlertaAsync(viajeId, "A01:PARQUEO");

        var (cliente, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (cliente)
        {
            var creada = await (await cliente.PostAsync($"/api/viajes/{viajeId}/justificaciones", Justificacion(50_000m))).JsonAsync();
            (await AlertaAsync(viajeId, "A01:PARQUEO")).Estado.ShouldBe(EstadoAlerta.Resuelta);
            (await AuditoriasAsync(AccionesAuditoria.AlertaResuelta, a01.Id)).ShouldBe(1);
            // Junio: con los 50.000 justificados el total escrito cuadra con el calculado y A02 también se resuelve.
            (await AlertaAsync(viajeId, "A02")).Estado.ShouldBe(EstadoAlerta.Resuelta);

            // Anular la justificación devuelve la diferencia: la misma fila vuelve a abrirse.
            var justificacionId = creada.GetProperty("justificaciones").EnumerateArray().Single().GetProperty("id").GetInt32();
            (await cliente.PostAsync($"/api/viajes/{viajeId}/justificaciones/{justificacionId}/anular", new { motivo = "Era otro gasto." }))
                .StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var reabierta = await AlertaAsync(viajeId, "A01:PARQUEO");
        reabierta.Id.ShouldBe(a01.Id);
        reabierta.Estado.ShouldBe(EstadoAlerta.Abierta);
        (await AuditoriasAsync(AccionesAuditoria.AlertaReabierta, a01.Id)).ShouldBe(1);
    }

    [Fact]
    public async Task ClaveQueDesaparece_DecididaPasaAResueltaConservandoLaDecision()
    {
        var viajeId = await SembrarAsync();
        await ReevaluarAsync(viajeId);
        await DecidirAsync(viajeId, "A01:PARQUEO", EstadoAlerta.Rechazada);

        var (cliente, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (cliente)
        {
            (await cliente.PostAsync($"/api/viajes/{viajeId}/justificaciones", Justificacion(50_000m))).StatusCode.ShouldBe(HttpStatusCode.Created);
        }

        var a01 = await AlertaAsync(viajeId, "A01:PARQUEO");
        a01.Estado.ShouldBe(EstadoAlerta.Resuelta);
        a01.DecididaEn.ShouldNotBeNull();
        a01.Comentario.ShouldBe("Revisado.");
        (await AuditoriasAsync(AccionesAuditoria.AlertaResuelta, a01.Id)).ShouldBe(1);
    }

    [Fact]
    public async Task RojaAceptada_LlegaElSoporteQueFaltaba_QuedaResueltaYElViajeNoQuedaRojo()
    {
        var viajeId = await SembrarAsync();
        await ReevaluarAsync(viajeId);
        await DecidirAsync(viajeId, "A02", EstadoAlerta.Aceptada);
        await DecidirAsync(viajeId, "A03", EstadoAlerta.Aceptada);
        (await SemaforoAsync(viajeId)).ShouldBe(Semaforo.Rojo); // rojas aceptadas

        var (soporteId, version) = await DbAsync(async db =>
        {
            var s = Soporte(viajeId, "PARQUEO", 50_000m, EstadoSoporte.Leido);
            db.Soportes.Add(s);
            await db.SaveChangesAsync();
            return (s.Id, s.Version);
        });
        var (cliente, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (cliente)
        {
            (await cliente.PostAsync($"/api/soportes/{soporteId}/aceptar", new { version })).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var a02 = await AlertaAsync(viajeId, "A02");
        a02.Estado.ShouldBe(EstadoAlerta.Resuelta);
        a02.Nivel.ShouldBe(NivelAlerta.Roja);
        a02.Comentario.ShouldBe("Revisado.");
        (await AlertasAsync(viajeId)).ShouldAllBe(a => a.Estado == EstadoAlerta.Resuelta);
        (await SemaforoAsync(viajeId)).ShouldBe(Semaforo.Verde);
    }

    [Fact]
    public async Task Auditoria_VaEnLaMismaTransaccion()
    {
        var viajeId = await SembrarAsync();
        await ReevaluarAsync(viajeId);
        var a01 = await AlertaAsync(viajeId, "A01:PARQUEO");
        await DbAsync(async db =>
        {
            db.JustificacionesSinSoporte.Add(new JustificacionSinSoporte
            {
                ViajeId = viajeId, Categoria = "PARQUEO", Valor = 50_000m, Texto = "Prueba.", CreadaEn = DateTime.UtcNow,
            });
            return await db.SaveChangesAsync();
        });

        // Reevaluación que se revierte: ni la alerta ni su auditoría quedan.
        (await ReevaluarAsync(viajeId, confirmar: false)).ShouldNotBeEmpty();
        (await AlertaAsync(viajeId, "A01:PARQUEO")).Estado.ShouldBe(EstadoAlerta.Abierta);
        (await AuditoriasAsync(AccionesAuditoria.AlertaResuelta, a01.Id)).ShouldBe(0);

        await ReevaluarAsync(viajeId);
        (await AlertaAsync(viajeId, "A01:PARQUEO")).Estado.ShouldBe(EstadoAlerta.Resuelta);
        (await AuditoriasAsync(AccionesAuditoria.AlertaResuelta, a01.Id)).ShouldBe(1);
    }

    [Fact]
    public async Task AceptarSoporte_ReevaluaEnLaMismaOperacion()
    {
        var viajeId = await SembrarAsync();
        await ReevaluarAsync(viajeId);
        var (soporteId, version) = await DbAsync(async db =>
        {
            var s = Soporte(viajeId, "PARQUEO", 50_000m, EstadoSoporte.Leido);
            db.Soportes.Add(s);
            await db.SaveChangesAsync();
            return (s.Id, s.Version);
        });

        var (cliente, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (cliente)
        {
            (await cliente.PostAsync($"/api/soportes/{soporteId}/aceptar", new { version })).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        (await AlertaAsync(viajeId, "A01:PARQUEO")).Estado.ShouldBe(EstadoAlerta.Resuelta);
        (await AlertaAsync(viajeId, "A02")).Estado.ShouldBe(EstadoAlerta.Resuelta); // ahora soportes + porcentaje = escrito
    }

    [Fact]
    public async Task ModoPlanilla_SinAlertas()
    {
        var viajeId = await SembrarAsync(ModoLiquidacion.Planilla);
        await ReevaluarAsync(viajeId);
        (await AlertasAsync(viajeId)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Reevaluar_SinTransaccion_Falla()
    {
        var viajeId = await SembrarAsync();
        await Should.ThrowAsync<InvalidOperationException>(() => Sembrador.EnScopeAsync(_fabrica, sp =>
            sp.GetRequiredService<IReevaluadorAlertas>().ReevaluarAsync(viajeId)));
    }

    [Fact]
    public async Task ClaveUnicaPorViaje()
    {
        var viajeId = await SembrarAsync();
        await ReevaluarAsync(viajeId);
        var sql = $"INSERT INTO alertas_viaje (viaje_id, codigo, clave, nivel, detalle, valores_hash, estado, creada_en, actualizada_en) " +
                  $"VALUES ({viajeId}, 'A02', 'A02', 'Roja', 'x', '{new string('0', 64)}', 'Abierta', now(), now())";
        await Should.ThrowAsync<Npgsql.PostgresException>(() => DbAsync(db => db.Database.ExecuteSqlRawAsync(sql)));
    }
}
