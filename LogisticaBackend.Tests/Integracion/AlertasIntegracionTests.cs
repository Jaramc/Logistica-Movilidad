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

    /// <summary>Reevalúa en una transacción propia, como lo hacen los enganches (con el conductor y el viaje tomados).</summary>
    private Task<IReadOnlyList<CambioAlerta>> ReevaluarAsync(int viajeId, bool confirmar = true) => Sembrador.EnScopeAsync(_fabrica, async sp =>
    {
        var db = sp.GetRequiredService<AppDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync();
        await sp.GetRequiredService<BloqueoViaje>().TomarViajeAsync(viajeId);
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

    // ------------------------------------------------------------ bloque 2b: A04, A05, A07, A08

    private static string Sha() => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Guid.NewGuid().ToByteArray()));

    /// <summary>Soporte leído en el viaje, con lo que diga <paramref name="ajustar"/> y, si se pide, una foto.</summary>
    private Task<int> SoporteLeidoAsync(int viajeId, Action<SoporteViaje>? ajustar = null, string? sha = null, long? phash = null) =>
        DbAsync(async db =>
        {
            var s = Soporte(viajeId, "PEAJES", 10_000m, EstadoSoporte.Leido);
            ajustar?.Invoke(s);
            if (sha is not null)
            {
                s.Archivos.Add(new SoporteArchivo
                {
                    NombreArchivo = "foto.jpg", ContentType = "image/jpeg", TamanoBytes = 100, Sha256 = sha,
                    RutaAlmacen = $"C0/{viajeId}/{sha}.jpg", PHash = phash,
                });
            }
            db.Soportes.Add(s);
            await db.SaveChangesAsync();
            return s.Id;
        });

    private async Task<List<AlertaViaje>> AlertasDeAsync(int viajeId, string codigo)
    {
        await ReevaluarAsync(viajeId);
        return (await AlertasAsync(viajeId)).Where(a => a.Codigo == codigo).ToList();
    }

    [Fact]
    public async Task A04_DuplicadoEnElViajeDeOtroConductor_RojaSoloEnElMasReciente()
    {
        var viajeOtro = await SembrarAsync();
        var viaje = await SembrarAsync();
        var cufe = Sha();
        var sha = Sha();
        var numero = "FE-" + Guid.NewGuid().ToString("N")[..6];
        var original = await SoporteLeidoAsync(viajeOtro, s => { s.Cufe = cufe; s.NitProveedor = "800197268"; s.NumeroFactura = numero; }, sha);
        var copia = await SoporteLeidoAsync(viaje, s => { s.Cufe = cufe; s.NitProveedor = "800197268"; s.NumeroFactura = numero; }, sha);

        var a04 = (await AlertasDeAsync(viaje, "A04")).ShouldHaveSingleItem();
        a04.Clave.ShouldBe($"A04:soporte:{copia}");
        a04.SoporteId.ShouldBe(copia);
        a04.Nivel.ShouldBe(NivelAlerta.Roja);
        a04.Detalle.ShouldContain($"mismo CUFE que el soporte #{original} (viaje #{viajeOtro})");
        a04.Detalle.ShouldContain($"mismo NIT y número de factura que el soporte #{original}");
        a04.Detalle.ShouldContain($"misma foto que el soporte #{original}");
        // El primero que lo trajo no queda marcado.
        (await AlertasDeAsync(viajeOtro, "A04")).ShouldBeEmpty();
    }

    private static readonly DateOnly DiaTiquete = new(2026, 11, 2);
    /// <summary>dHash al azar para cada prueba: la búsqueda de fotos parecidas cruza toda la base, que comparten las pruebas.</summary>
    private static long FotoAlAzar() => Random.Shared.NextInt64(long.MinValue, long.MaxValue);

    /// <summary>Lecturas de un tiquete (H15): valor, fecha y número leídos.</summary>
    private static Action<SoporteViaje> Leido(decimal? valor, DateOnly? fecha, string? numero = null) => s =>
    {
        s.Tipo = TipoSoporte.TiquetePeaje;
        s.ValorLeido = valor;
        s.FechaFactura = fecha;
        s.NumeroFactura = numero;
    };

    [Fact]
    public async Task A05_FotoParecidaConElMismoValorYFecha_Roja_YLaLejanaOLaDelMismoSoporteNo()
    {
        var viajeOtro = await SembrarAsync();
        var viaje = await SembrarAsync();
        var foto = FotoAlAzar();
        var original = await SoporteLeidoAsync(viajeOtro, Leido(18_700m, DiaTiquete, "T-1001"), sha: Sha(), phash: foto);
        // La misma foto recomprimida: 3 bits y las mismas lecturas (±$100).
        var parecida = await SoporteLeidoAsync(viaje, Leido(18_750m, DiaTiquete, "T-1001"), sha: Sha(), phash: foto ^ 0b10_0101);
        // 7 bits de la original y 10 de la parecida: no.
        await SoporteLeidoAsync(viaje, Leido(18_700m, DiaTiquete), sha: Sha(), phash: foto ^ 0x7F00);

        var a05 = (await AlertasDeAsync(viaje, "A05")).ShouldHaveSingleItem();
        a05.SoporteId.ShouldBe(parecida);
        a05.Nivel.ShouldBe(NivelAlerta.Roja);
        a05.Detalle.ShouldBe($"Foto casi idéntica a la del soporte #{original}, con el mismo valor y fecha.");

        // Dos fotos casi iguales dentro del mismo soporte no cuentan.
        var otroViaje = await SembrarAsync();
        var mismo = await SoporteLeidoAsync(otroViaje, Leido(18_700m, DiaTiquete), sha: Sha(), phash: 0x1234_5678_0000_0000L);
        await DbAsync(async db =>
        {
            db.SoporteArchivos.Add(new SoporteArchivo
            {
                SoporteId = mismo, NombreArchivo = "foto2.jpg", ContentType = "image/jpeg", TamanoBytes = 100, Sha256 = Sha(),
                RutaAlmacen = $"C0/{otroViaje}/x.jpg", PHash = 0x1234_5678_0000_0001L,
            });
            return await db.SaveChangesAsync();
        });
        (await AlertasDeAsync(otroViaje, "A05")).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(23_900, "2026-11-02", "T-2002")] // misma caseta, otro número y otro valor
    [InlineData(23_900, "2026-11-02", null)]     // otro valor
    [InlineData(18_700, "2026-11-03", null)]     // otra fecha
    [InlineData(18_700, "2026-11-02", "T-2002")] // mismo valor y fecha, pero otro número
    public async Task A05_MismaCasetaConLecturasDistintas_SinAlerta(int valor, string fecha, string? numero)
    {
        var viajeOtro = await SembrarAsync();
        var viaje = await SembrarAsync();
        var foto = FotoAlAzar();
        await SoporteLeidoAsync(viajeOtro, Leido(18_700m, DiaTiquete, "T-1001"), sha: Sha(), phash: foto);
        await SoporteLeidoAsync(viaje, Leido(valor, DateOnly.Parse(fecha), numero), sha: Sha(), phash: foto ^ 0b1);

        (await AlertasDeAsync(viaje, "A05")).ShouldBeEmpty();
    }

    [Fact]
    public async Task A05_SinValorOFechaLeidos_Amarilla()
    {
        var viajeOtro = await SembrarAsync();
        var viaje = await SembrarAsync();
        var foto = FotoAlAzar();
        var original = await SoporteLeidoAsync(viajeOtro, Leido(18_700m, DiaTiquete), sha: Sha(), phash: foto);
        var sinLectura = await SoporteLeidoAsync(viaje, Leido(null, null), sha: Sha(), phash: foto ^ 0b11);

        var a05 = (await AlertasDeAsync(viaje, "A05")).ShouldHaveSingleItem();
        a05.SoporteId.ShouldBe(sinLectura);
        a05.Nivel.ShouldBe(NivelAlerta.Amarilla);
        a05.Detalle.ShouldBe($"Foto parecida a la del soporte #{original}; no se pudo comparar el valor o la fecha.");
    }

    /// <summary>A05 del viaje en cualquier estado (vigentes y resueltas), después de reevaluar.</summary>
    private async Task<List<AlertaViaje>> A05EnCualquierEstadoAsync(int viajeId)
    {
        await ReevaluarAsync(viajeId);
        return await DbAsync(db => db.AlertasViaje.AsNoTracking().Where(a => a.ViajeId == viajeId && a.Codigo == "A05").ToListAsync());
    }

    [Fact]
    public async Task A05_ElNuevoSinLeerNoSeEvalua_YLeidoConOtrasLecturasNuncaDejaAlerta()
    {
        // H15: el tiquete llega de SharePoint (Recibido) antes de que el lector lo lea. No debe quedar una
        // amarilla pasajera: ni mientras espera ni después, cuando se lee con otro valor y otra fecha.
        var viajeOtro = await SembrarAsync();
        var viaje = await SembrarAsync();
        var foto = FotoAlAzar();
        await SoporteLeidoAsync(viajeOtro, Leido(18_700m, DiaTiquete, "T-1001"), sha: Sha(), phash: foto);
        var nuevo = await SoporteLeidoAsync(viaje, s =>
        {
            Leido(null, null)(s);
            s.Estado = EstadoSoporte.Recibido;
        }, sha: Sha(), phash: foto ^ 0b101);

        (await A05EnCualquierEstadoAsync(viaje)).ShouldBeEmpty();

        await DbAsync(async db =>
        {
            var s = await db.Soportes.SingleAsync(x => x.Id == nuevo);
            Leido(23_900m, new DateOnly(2026, 11, 4), "T-2002")(s);
            s.Estado = EstadoSoporte.Leido;
            return await db.SaveChangesAsync();
        });
        (await A05EnCualquierEstadoAsync(viaje)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A05_SiElAnteriorTerminaSinLectura_LaAmarillaSiAparece()
    {
        var viajeOtro = await SembrarAsync();
        var viaje = await SembrarAsync();
        var foto = FotoAlAzar();
        var anterior = await SoporteLeidoAsync(viajeOtro, s =>
        {
            Leido(null, null)(s);
            s.Estado = EstadoSoporte.Recibido;
        }, sha: Sha(), phash: foto);
        var nuevo = await SoporteLeidoAsync(viaje, Leido(18_700m, DiaTiquete), sha: Sha(), phash: foto ^ 0b11);

        // Mientras el anterior espera al lector, ese par no cuenta.
        (await A05EnCualquierEstadoAsync(viaje)).ShouldBeEmpty();

        // El lector agota los intentos sin lectura: queda Leido, sin valor ni fecha (como A17).
        await DbAsync(async db =>
        {
            var s = await db.Soportes.SingleAsync(x => x.Id == anterior);
            s.Estado = EstadoSoporte.Leido;
            s.FuenteLectura = FuenteLectura.Ninguna;
            s.IntentosLectura = LogisticaBackend.Services.LecturaSoportes.LectorSoportes.MaximoIntentos;
            return await db.SaveChangesAsync();
        });
        var a05 = (await A05EnCualquierEstadoAsync(viaje)).ShouldHaveSingleItem();
        a05.SoporteId.ShouldBe(nuevo);
        a05.Estado.ShouldBe(EstadoAlerta.Abierta);
        a05.Nivel.ShouldBe(NivelAlerta.Amarilla);
        a05.Detalle.ShouldBe($"Foto parecida a la del soporte #{anterior}; no se pudo comparar el valor o la fecha.");
    }

    [Fact]
    public async Task A05_UsaElValorAceptadoSiLaAdministracionLoCorrigio_NuncaElDelConductor()
    {
        var viajeOtro = await SembrarAsync();
        var viaje = await SembrarAsync();
        var foto = FotoAlAzar();
        // El conductor escribió lo mismo en los dos (18.700); la administración corrigió el primero a 23.900.
        await SoporteLeidoAsync(viajeOtro, s =>
        {
            Leido(18_700m, DiaTiquete)(s);
            s.Estado = EstadoSoporte.Aceptado;
            s.ValorAceptado = 23_900m;
        }, sha: Sha(), phash: foto);
        await SoporteLeidoAsync(viaje, Leido(18_700m, DiaTiquete), sha: Sha(), phash: foto ^ 0b1);

        (await AlertasDeAsync(viaje, "A05")).ShouldBeEmpty();
    }

    [Fact]
    public async Task A05_RojaViejaEntreDosTiquetesDistintos_QuedaResuelta()
    {
        // H15: una A05 roja de antes, con la regla vieja (solo la foto), entre dos tiquetes de la misma
        // caseta con otro número, valor y fecha. Al reevaluar con la regla nueva, se resuelve sola.
        var viajeOtro = await SembrarAsync();
        var viaje = await SembrarAsync();
        var foto = FotoAlAzar();
        var original = await SoporteLeidoAsync(viajeOtro, Leido(18_700m, DiaTiquete, "T-1001"), sha: Sha(), phash: foto);
        var otro = await SoporteLeidoAsync(viaje, Leido(23_900m, new DateOnly(2026, 11, 4), "T-2002"), sha: Sha(), phash: foto ^ 0b101);
        await DbAsync(async db =>
        {
            var ahora = DateTime.UtcNow;
            db.AlertasViaje.Add(new AlertaViaje
            {
                ViajeId = viaje, SoporteId = otro, Codigo = "A05", Clave = $"A05:soporte:{otro}", Nivel = NivelAlerta.Roja,
                Detalle = $"Soporte #{otro}: una foto es casi idéntica a la de el soporte #{original} (viaje #{viajeOtro}).",
                ValoresHash = new AlertaEvaluada("A05", $"A05:soporte:{otro}", NivelAlerta.Roja, "", otro, $"{original}").ValoresHash,
                Estado = EstadoAlerta.Abierta, CreadaEn = ahora, ActualizadaEn = ahora,
            });
            return await db.SaveChangesAsync();
        });

        await ReevaluarAsync(viaje);

        var alerta = await AlertaAsync(viaje, $"A05:soporte:{otro}");
        alerta.Estado.ShouldBe(EstadoAlerta.Resuelta);
    }

    [Fact]
    public async Task A07_CompradorDistintoDeLaEmpresaYDelConductor()
    {
        var viaje = await SembrarAsync();
        var cedula = await DbAsync(db => db.Viajes.Where(v => v.Id == viaje).Select(v => v.Conductor!.Cedula).SingleAsync());
        await SoporteLeidoAsync(viaje, s => { s.Tipo = TipoSoporte.FacturaElectronica; s.NitComprador = "900123456"; });   // la empresa (prueba)
        await SoporteLeidoAsync(viaje, s => { s.Tipo = TipoSoporte.FacturaElectronica; s.NitComprador = cedula; });        // el conductor
        var tercero = await SoporteLeidoAsync(viaje, s => { s.Tipo = TipoSoporte.FacturaElectronica; s.NitComprador = "800111222"; });
        await SoporteLeidoAsync(viaje, s => { s.Tipo = TipoSoporte.TiquetePeaje; s.NitComprador = "800111222"; });          // tiquete: no

        var a07 = (await AlertasDeAsync(viaje, "A07")).ShouldHaveSingleItem();
        a07.SoporteId.ShouldBe(tercero);
        a07.Nivel.ShouldBe(NivelAlerta.Amarilla);
        a07.Detalle.ShouldNotContain("800111222");
        a07.Detalle.ShouldNotContain(cedula);
    }

    [Fact]
    public async Task A08_QrDistintoDeLoImpreso_Roja()
    {
        var viaje = await SembrarAsync();
        var distinto = await SoporteLeidoAsync(viaje, s => { s.Tipo = TipoSoporte.FacturaElectronica; s.ValorLeido = 52_000m; s.ValorImpreso = 58_000m; });
        await SoporteLeidoAsync(viaje, s => { s.Tipo = TipoSoporte.FacturaElectronica; s.ValorLeido = 52_000m; s.ValorImpreso = 52_050m; });

        var a08 = (await AlertasDeAsync(viaje, "A08")).ShouldHaveSingleItem();
        a08.SoporteId.ShouldBe(distinto);
        a08.Nivel.ShouldBe(NivelAlerta.Roja);
    }

    // ------------------------------------------------------------ bloque 2c: A13 y la tarea diaria

    /// <summary>Servicios con un reloj fijo (la tabla de movimientos es de solo inserción: no se pueden envejecer partidas).</summary>
    private Task<T> ConRelojAsync<T>(TimeSpan adelante, Func<AppDbContext, TareaAlertasDiaria, ICuentaConductorService, Task<T>> accion) =>
        Sembrador.EnScopeAsync(_fabrica, async sp =>
        {
            var reloj = new LogisticaBackend.Tests.Soporte.RelojFijo(DateTimeOffset.UtcNow + adelante);
            var db = sp.GetRequiredService<AppDbContext>();
            var reevaluador = new ReevaluadorAlertas(db, sp.GetRequiredService<BloqueoViaje>(), sp.GetRequiredService<IConciliacionService>(), sp.GetRequiredService<IAuditoriaService>(),
                sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<LogisticaBackend.Configuration.AlertasOptions>>(),
                sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<LogisticaBackend.Configuration.EmpresaOptions>>(), reloj);
            var tarea = new TareaAlertasDiaria(db, sp.GetRequiredService<BloqueoViaje>(), reevaluador, Microsoft.Extensions.Logging.Abstractions.NullLogger<TareaAlertasDiaria>.Instance);
            var cuenta = new CuentaConductorService(db, reloj, sp.GetRequiredService<IAuditoriaService>(), sp.GetRequiredService<IConciliacionService>(), reevaluador, sp.GetRequiredService<BloqueoViaje>());
            return await accion(db, tarea, cuenta);
        });

    private async Task<(int ViajeId, int ConductorId)> AprobadoAsync()
    {
        var viajeId = await SembrarAsync();
        var (cliente, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (cliente)
        {
            await AprobacionPruebas.AprobarOkAsync(cliente, viajeId, _fabrica);
        }
        var conductorId = await DbAsync(db => db.Viajes.Where(v => v.Id == viajeId).Select(v => v.ConductorId).SingleAsync());
        return (viajeId, conductorId);
    }

    [Fact]
    public async Task A13_TareaDiaria_AparecePasadoElPlazoYUnPagoLaResuelve()
    {
        var (viajeId, conductorId) = await AprobadoAsync(); // partida de 19.200 a favor del conductor

        // A los 30 días todavía no.
        await ConRelojAsync(TimeSpan.FromDays(30), (_, tarea, _) => tarea.EjecutarAsync());
        (await AlertasAsync(viajeId)).ShouldNotContain(a => a.Codigo == "A13");

        // A los 31, la tarea diaria la crea; correrla otra vez no cambia nada.
        (await ConRelojAsync(TimeSpan.FromDays(31), (_, tarea, _) => tarea.EjecutarAsync())).ShouldBeGreaterThanOrEqualTo(1);
        var a13 = await AlertaAsync(viajeId, "A13");
        a13.Estado.ShouldBe(EstadoAlerta.Abierta);
        a13.Nivel.ShouldBe(NivelAlerta.Amarilla);
        await ConRelojAsync(TimeSpan.FromDays(32), (_, tarea, _) => tarea.EjecutarAsync());
        (await AlertaAsync(viajeId, "A13")).Version.ShouldBe(a13.Version);

        // Un pago parcial no la resuelve (cambia el pendiente); el que salda la partida sí, en su misma transacción.
        await ConRelojAsync(TimeSpan.FromDays(32), (_, _, cuenta) => cuenta.RegistrarPagoAsync(conductorId, viajeId, TipoPago.PagoEmpresa, 10_000m,
            DateOnly.FromDateTime(DateTime.UtcNow), null, "Transferencia", null, null));
        var parcial = await AlertaAsync(viajeId, "A13");
        parcial.Estado.ShouldBe(EstadoAlerta.Abierta);
        parcial.Detalle.ShouldContain("$9.200");

        await ConRelojAsync(TimeSpan.FromDays(33), (_, _, cuenta) => cuenta.RegistrarPagoAsync(conductorId, viajeId, TipoPago.PagoEmpresa, 9_200m,
            DateOnly.FromDateTime(DateTime.UtcNow), null, "Transferencia", null, null));
        (await AlertaAsync(viajeId, "A13")).Estado.ShouldBe(EstadoAlerta.Resuelta);
        (await DbAsync(db => db.Viajes.Where(v => v.Id == viajeId).Select(v => v.Estado).SingleAsync())).ShouldBe(EstadoViaje.Saldado);
        (await AuditoriasAsync(AccionesAuditoria.AlertaResuelta, a13.Id)).ShouldBe(1);
    }

    [Fact]
    public async Task TareaDiaria_SoloViajesAprobadosEnModoSoportes()
    {
        var abierto = await SembrarAsync();
        var planilla = await SembrarAsync(ModoLiquidacion.Planilla);
        var (aprobado, _) = await AprobadoAsync();
        var antes = await DbAsync(db => db.AlertasViaje.CountAsync(a => a.ViajeId == abierto || a.ViajeId == planilla));

        await ConRelojAsync(TimeSpan.FromDays(40), (_, tarea, _) => tarea.EjecutarAsync());

        (await AlertasAsync(aprobado)).ShouldContain(a => a.Codigo == "A13");
        (await DbAsync(db => db.AlertasViaje.CountAsync(a => a.ViajeId == abierto || a.ViajeId == planilla))).ShouldBe(antes);
    }

    [Fact]
    public async Task Aprobar_ReevaluaEnLaMismaTransaccionDelCierre()
    {
        var (viajeId, _) = await AprobadoAsync();
        // A03 ya usa el saldo de antes del cierre (0) y el saldo del viaje calculado: sigue abierta y con el mismo texto.
        (await AlertaAsync(viajeId, "A03")).Detalle.ShouldContain("saldo anterior $0");
    }

    // ------------------------------------------------------------ bloque 3: semáforo, decisión y aprobación

    private async Task<int> SembrarConAlertasAsync()
    {
        var viajeId = await SembrarAsync(); // A01 amarilla, A02 y A03 rojas
        await ReevaluarAsync(viajeId);
        return viajeId;
    }

    private static Task<HttpResponseMessage> DecidirAsync(ClienteApi cliente, int viajeId, AlertaViaje alerta, string decision, string comentario = "Revisado.") =>
        cliente.PostAsync($"/api/viajes/{viajeId}/alertas/{alerta.Id}/decidir", new { decision, comentario, version = alerta.Version });

    private async Task<Semaforo> SemaforoGuardadoAsync(int viajeId) =>
        await DbAsync(db => db.Viajes.Where(v => v.Id == viajeId).Select(v => v.Semaforo).SingleAsync());

    [Fact]
    public async Task Semaforo_SeGuardaEnElViajeYSigueLasDecisiones()
    {
        var viajeId = await SembrarConAlertasAsync();
        (await SemaforoGuardadoAsync(viajeId)).ShouldBe(Semaforo.Rojo);

        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            // Las rojas aceptadas siguen contando: rojo.
            (await DecidirAsync(admin, viajeId, await AlertaAsync(viajeId, "A02"), "Aceptar")).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await DecidirAsync(admin, viajeId, await AlertaAsync(viajeId, "A03"), "Aceptar")).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await SemaforoGuardadoAsync(viajeId)).ShouldBe(Semaforo.Rojo);

            // Con los 50.000 justificados se resuelven A01, A02 y A03: las Resuelta no cuentan, aunque estuvieran aceptadas.
            (await admin.PostAsync($"/api/viajes/{viajeId}/justificaciones", Justificacion(50_000m))).StatusCode.ShouldBe(HttpStatusCode.Created);
            (await SemaforoGuardadoAsync(viajeId)).ShouldBe(Semaforo.Verde);

            var lista = await (await admin.GetAsync($"/api/viajes/{viajeId}/alertas")).JsonAsync();
            lista.GetProperty("semaforo").GetString().ShouldBe("Verde");
            lista.GetProperty("alertasAbiertas").GetInt32().ShouldBe(0);
            lista.GetProperty("alertas").EnumerateArray().ShouldAllBe(a => a.GetProperty("estado").GetString() == "Resuelta");
        }
    }

    [Fact]
    public async Task Semaforo_AmarillaAbiertaEsAmarilloYDecididaVerde()
    {
        // Sin rojas: con los 50.000 justificados de PARQUEO se van A01, A02 y A03; queda una amarilla (A16).
        var viajeId = await SembrarAsync();
        var soporteId = await SoporteLeidoAsync(viajeId, s => { s.ValorConductor = 60_000m; s.ValorLeido = 50_000m; });
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            (await admin.PostAsync($"/api/viajes/{viajeId}/justificaciones", Justificacion(50_000m))).StatusCode.ShouldBe(HttpStatusCode.Created);
            (await SemaforoGuardadoAsync(viajeId)).ShouldBe(Semaforo.Amarillo);
            (await DecidirAsync(admin, viajeId, await AlertaAsync(viajeId, $"A16:soporte:{soporteId}"), "Rechazar", "Valor mal escrito.")).StatusCode
                .ShouldBe(HttpStatusCode.OK);
            (await SemaforoGuardadoAsync(viajeId)).ShouldBe(Semaforo.Verde); // una amarilla decidida no cuenta
        }
    }

    [Fact]
    public async Task Decidir_RojaSoloLaAceptaUnAdministrador()
    {
        var viajeId = await SembrarConAlertasAsync();
        var (revisor, usuario) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (revisor)
        {
            (await DecidirAsync(revisor, viajeId, await AlertaAsync(viajeId, "A02"), "Aceptar")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await AlertaAsync(viajeId, "A02")).Estado.ShouldBe(EstadoAlerta.Abierta);

            // Un Revisor sí puede rechazar una roja y aceptar una amarilla.
            (await DecidirAsync(revisor, viajeId, await AlertaAsync(viajeId, "A02"), "Rechazar", "Es un problema real.")).StatusCode.ShouldBe(HttpStatusCode.OK);
            var a01 = await AlertaAsync(viajeId, "A01:PARQUEO");
            var r = await DecidirAsync(revisor, viajeId, a01, "Aceptar", "Parqueadero conocido.");
            r.StatusCode.ShouldBe(HttpStatusCode.OK);
            var dto = (await r.JsonAsync()).GetProperty("alertas").EnumerateArray().Single(a => a.GetProperty("clave").GetString() == "A01:PARQUEO");
            dto.GetProperty("estado").GetString().ShouldBe("Aceptada");
            dto.GetProperty("comentario").GetString().ShouldBe("Parqueadero conocido.");
            dto.GetProperty("decididaPor").GetGuid().ShouldBe(usuario.Id);
        }

        var a01Id = (await AlertaAsync(viajeId, "A01:PARQUEO")).Id.ToString();
        var auditoria = await DbAsync(db => db.Auditoria.AsNoTracking()
            .SingleAsync(a => a.Accion == AccionesAuditoria.AlertaDecidida && a.EntidadId == a01Id));
        auditoria.Detalle!.ShouldContain("\"decision\": \"Aceptada\"");
    }

    [Fact]
    public async Task Decidir_ValidacionesYConcurrencia()
    {
        var viajeId = await SembrarConAlertasAsync();
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        var (consulta, _) = await Sembrador.SesionAsync(_fabrica, Roles.Consulta);
        using (admin)
        using (consulta)
        {
            var a01 = await AlertaAsync(viajeId, "A01:PARQUEO");
            (await DecidirAsync(admin, viajeId, a01, "Aceptar", " ")).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);   // comentario obligatorio
            (await DecidirAsync(admin, viajeId, a01, "Ignorar")).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await DecidirAsync(consulta, viajeId, a01, "Aceptar")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await admin.PostAsync($"/api/viajes/{viajeId}/alertas/999999/decidir", new { decision = "Aceptar", comentario = "x", version = 0u }))
                .StatusCode.ShouldBe(HttpStatusCode.NotFound);

            (await DecidirAsync(admin, viajeId, a01, "Aceptar")).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await DecidirAsync(admin, viajeId, a01, "Rechazar")).StatusCode.ShouldBe(HttpStatusCode.Conflict); // versión vieja (xmin)

            // Una resuelta no se decide.
            (await admin.PostAsync($"/api/viajes/{viajeId}/justificaciones", Justificacion(50_000m))).StatusCode.ShouldBe(HttpStatusCode.Created);
            var resuelta = await AlertaAsync(viajeId, "A01:PARQUEO");
            resuelta.Estado.ShouldBe(EstadoAlerta.Resuelta);
            (await DecidirAsync(admin, viajeId, resuelta, "Aceptar")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        }
    }

    [Fact]
    public async Task Decidir_RechazarLaAlertaDeUnSoporteNoRechazaElSoporte()
    {
        var viajeId = await SembrarAsync();
        var soporteId = await SoporteLeidoAsync(viajeId, s => { s.ValorConductor = 60_000m; s.ValorLeido = 50_000m; }); // A16
        await ReevaluarAsync(viajeId);
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            var a16 = await AlertaAsync(viajeId, $"A16:soporte:{soporteId}");
            (await DecidirAsync(admin, viajeId, a16, "Rechazar", "El valor no cuadra.")).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
        (await DbAsync(db => db.Soportes.Where(s => s.Id == soporteId).Select(s => s.Estado).SingleAsync())).ShouldBe(EstadoSoporte.Leido);
    }

    [Fact]
    public async Task Aprobar_ConAlertasAbiertas_422ConLaLista()
    {
        var viajeId = await SembrarConAlertasAsync();
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            var r = await admin.PostAsync($"/api/viajes/{viajeId}/aprobar", new { justificacion = "Quiero aprobar." });
            r.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            var problema = await r.JsonAsync();
            problema.GetProperty("detail").GetString().ShouldBe(CuentaConductorService.MensajeAlertasAbiertas);
            problema.GetProperty("alertasAbiertas").EnumerateArray().Select(a => a.GetProperty("codigo").GetString()).Order()
                .ShouldBe(["A01", "A02", "A03"]);
        }
        (await DbAsync(db => db.Viajes.Where(v => v.Id == viajeId).Select(v => v.Estado).SingleAsync())).ShouldBe(EstadoViaje.Abierto);
        (await DbAsync(db => db.MovimientosSaldo.CountAsync(m => m.ViajeId == viajeId))).ShouldBe(0);
    }

    [Fact]
    public async Task Aprobar_EnRojo_RevisorNo_AdministradorSoloConJustificacion()
    {
        var viajeId = await SembrarConAlertasAsync();
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        var (revisor, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (admin)
        using (revisor)
        {
            await AprobacionPruebas.DecidirTodasAsync(admin, viajeId); // rojas aceptadas: sigue en rojo
            (await SemaforoGuardadoAsync(viajeId)).ShouldBe(Semaforo.Rojo);

            var r = await revisor.PostAsync($"/api/viajes/{viajeId}/aprobar", new { justificacion = "Lo apruebo." });
            r.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await r.JsonAsync()).GetProperty("detail").GetString().ShouldBe(CuentaConductorService.MensajeRojoSoloAdministrador);

            var sinJustificacion = await admin.PostAsync($"/api/viajes/{viajeId}/aprobar");
            sinJustificacion.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await sinJustificacion.JsonAsync()).GetProperty("detail").GetString().ShouldBe(CuentaConductorService.MensajeRojoSinJustificacion);
            (await admin.PostAsync($"/api/viajes/{viajeId}/aprobar", new { justificacion = "  " })).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

            var ok = await admin.PostAsync($"/api/viajes/{viajeId}/aprobar", new { justificacion = "Diferencias conocidas; se cobran en la próxima quincena." });
            ok.StatusCode.ShouldBe(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync());
            var detalle = (await ok.JsonAsync()).GetProperty("viaje");
            detalle.GetProperty("estado").GetString().ShouldBe("Aprobado");
            detalle.GetProperty("semaforo").GetString().ShouldBe("Rojo");
            detalle.GetProperty("justificacionAprobacion").GetString().ShouldBe("Diferencias conocidas; se cobran en la próxima quincena.");
        }

        (await DbAsync(db => db.Viajes.Where(v => v.Id == viajeId).Select(v => v.JustificacionAprobacion).SingleAsync()))
            .ShouldBe("Diferencias conocidas; se cobran en la próxima quincena.");
        (await DbAsync(db => db.Auditoria.AsNoTracking().SingleAsync(a => a.Accion == AccionesAuditoria.ViajeCerrado && a.EntidadId == viajeId.ToString())))
            .Detalle!.ShouldContain("se cobran en la próxima quincena");
    }

    [Fact]
    public async Task RojaRechazada_ElViajeSigueEnRojoYElRevisorNoApruebaSinAdministrador()
    {
        var viajeId = await SembrarConAlertasAsync();
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        var (revisor, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (admin)
        using (revisor)
        {
            await AprobacionPruebas.DecidirTodasAsync(revisor, viajeId, "Rechazar"); // un Revisor sí puede rechazar rojas
            (await AlertasAsync(viajeId)).ShouldAllBe(a => a.Estado == EstadoAlerta.Rechazada);
            (await SemaforoGuardadoAsync(viajeId)).ShouldBe(Semaforo.Rojo); // "es un problema real": no queda verde

            var r = await revisor.PostAsync($"/api/viajes/{viajeId}/aprobar");
            r.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await r.JsonAsync()).GetProperty("detail").GetString().ShouldBe(CuentaConductorService.MensajeRojoSoloAdministrador);
        }
        (await DbAsync(db => db.Viajes.Where(v => v.Id == viajeId).Select(v => v.Estado).SingleAsync())).ShouldBe(EstadoViaje.Abierto);
    }

    [Fact]
    public async Task SoporteRechazado_SusAlertasSeResuelven_YAlAceptarloOtraVezSeReabren()
    {
        // Un viaje sin otras alertas: PARQUEO justificado, así que A01, A02 y A03 no aparecen.
        var viajeId = await SembrarAsync();
        await DbAsync(async db =>
        {
            db.JustificacionesSinSoporte.Add(new JustificacionSinSoporte { ViajeId = viajeId, Categoria = "PARQUEO", Valor = 50_000m, Texto = "Prueba.", CreadaEn = DateTime.UtcNow });
            return await db.SaveChangesAsync();
        });
        var otroViaje = await SembrarAsync();
        var cufe = Sha();
        await SoporteLeidoAsync(otroViaje, s => s.Cufe = cufe);
        var copia = await SoporteLeidoAsync(viajeId, s => s.Cufe = cufe); // A04 roja
        await ReevaluarAsync(viajeId);
        (await AlertasAsync(viajeId)).Where(a => a.Estado != EstadoAlerta.Resuelta).Select(a => a.Clave).ShouldBe([$"A04:soporte:{copia}"]);
        (await SemaforoGuardadoAsync(viajeId)).ShouldBe(Semaforo.Rojo);

        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            // (b) Se rechaza el soporte: su valor ya no cuenta y la alerta se resuelve; sin más alertas, verde.
            var version = await DbAsync(db => db.Soportes.Where(s => s.Id == copia).Select(s => s.Version).SingleAsync());
            (await admin.PostAsync($"/api/soportes/{copia}/rechazar", new { motivo = "Factura duplicada.", version })).StatusCode.ShouldBe(HttpStatusCode.OK);
            var a04 = await AlertaAsync(viajeId, $"A04:soporte:{copia}");
            a04.Estado.ShouldBe(EstadoAlerta.Resuelta);
            (await AuditoriasAsync(AccionesAuditoria.AlertaResuelta, a04.Id)).ShouldBe(1);
            (await SemaforoGuardadoAsync(viajeId)).ShouldBe(Semaforo.Verde);

            // (c) Se vuelve a aceptar: la misma alerta se reabre.
            version = await DbAsync(db => db.Soportes.Where(s => s.Id == copia).Select(s => s.Version).SingleAsync());
            (await admin.PostAsync($"/api/soportes/{copia}/aceptar", new { version })).StatusCode.ShouldBe(HttpStatusCode.OK);
            var reabierta = await AlertaAsync(viajeId, $"A04:soporte:{copia}");
            reabierta.Id.ShouldBe(a04.Id);
            reabierta.Estado.ShouldBe(EstadoAlerta.Abierta);
            (await AuditoriasAsync(AccionesAuditoria.AlertaReabierta, a04.Id)).ShouldBe(1);
            (await SemaforoGuardadoAsync(viajeId)).ShouldBe(Semaforo.Rojo);
        }
    }

    [Fact]
    public async Task SoporteRechazado_TambienResuelveSuAlertaYaDecidida()
    {
        var viajeId = await SembrarAsync();
        var soporteId = await SoporteLeidoAsync(viajeId, s => { s.ValorConductor = 60_000m; s.ValorLeido = 50_000m; }); // A16
        await ReevaluarAsync(viajeId);
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            (await DecidirAsync(admin, viajeId, await AlertaAsync(viajeId, $"A16:soporte:{soporteId}"), "Rechazar", "No cuadra.")).StatusCode.ShouldBe(HttpStatusCode.OK);
            var version = await DbAsync(db => db.Soportes.Where(s => s.Id == soporteId).Select(s => s.Version).SingleAsync());
            (await admin.PostAsync($"/api/soportes/{soporteId}/rechazar", new { motivo = "No corresponde.", version })).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
        var a16 = await AlertaAsync(viajeId, $"A16:soporte:{soporteId}");
        a16.Estado.ShouldBe(EstadoAlerta.Resuelta);
        a16.Comentario.ShouldBe("No cuadra."); // conserva la decisión
    }

    [Fact]
    public async Task Bandeja_FiltraPorSemaforoYVehiculoYCuentaLasAbiertas()
    {
        var rojo = await SembrarConAlertasAsync();
        var vehiculoRojo = await DbAsync(db => db.Viajes.Where(v => v.Id == rojo).Select(v => v.VehiculoId).SingleAsync());
        var verde = await SembrarAsync(ModoLiquidacion.Planilla);
        var (consulta, _) = await Sembrador.SesionAsync(_fabrica, Roles.Consulta);
        using (consulta)
        {
            var porVehiculo = await (await consulta.GetAsync($"/api/viajes?vehiculoId={vehiculoRojo}&semaforo=Rojo")).JsonAsync();
            var item = porVehiculo.GetProperty("items").EnumerateArray().ShouldHaveSingleItem();
            item.GetProperty("id").GetInt32().ShouldBe(rojo);
            item.GetProperty("semaforo").GetString().ShouldBe("Rojo");
            item.GetProperty("alertasAbiertas").GetInt32().ShouldBe(3);

            var verdes = await (await consulta.GetAsync("/api/viajes?semaforo=Verde&tamano=100")).JsonAsync();
            verdes.GetProperty("items").EnumerateArray().ShouldAllBe(v => v.GetProperty("semaforo").GetString() == "Verde");
            verdes.GetProperty("items").EnumerateArray().ShouldNotContain(v => v.GetProperty("id").GetInt32() == rojo);

            (await consulta.GetAsync($"/api/viajes/{verde}")).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await consulta.GetAsync("/api/viajes?semaforo=Morado")).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        }
    }
}
