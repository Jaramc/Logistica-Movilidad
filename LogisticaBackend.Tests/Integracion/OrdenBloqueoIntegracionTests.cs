using System.Collections.Concurrent;
using System.Net;
using System.Text.RegularExpressions;
using LogisticaBackend.Auth;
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

/// <summary>
/// Orden único de bloqueo (docs/bloqueos.md), H36 y H37: toda operación toma primero al conductor,
/// después el viaje, y revisa el estado después. Donde el orden importa, un bloqueo retenido en otra
/// conexión detiene las dos operaciones en la fila del conductor y se sueltan en un orden conocido.
/// </summary>
[Collection(ColeccionIntegracion.Nombre)]
public partial class OrdenBloqueoIntegracionTests
{
    private readonly FabricaApi _fabrica;
    private readonly SitioViajesFalso _sitio;

    public OrdenBloqueoIntegracionTests(PostgresFixture postgres)
    {
        _fabrica = Fabricas.SharePoint(postgres);
        _sitio = _fabrica.Services.GetRequiredService<SitioViajesFalso>();
    }

    // ------------------------------------------------------------------ el ayudante

    [Fact]
    public void NingunaConsultaTomaBloqueosAMano_SoloBloqueoViaje()
    {
        var raiz = new DirectoryInfo(AppContext.BaseDirectory);
        while (raiz is not null && !File.Exists(Path.Combine(raiz.FullName, "LogisticaBackend", "LogisticaBackend.csproj"))) raiz = raiz.Parent;
        raiz.ShouldNotBeNull("No se encontró el código del backend.");

        var backend = Path.Combine(raiz.FullName, "LogisticaBackend");
        var aMano = Directory.EnumerateFiles(backend, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}")
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                && Path.GetFileName(f) != "BloqueoViaje.cs")
            .SelectMany(f => File.ReadLines(f).Select((linea, i) => (Archivo: Path.GetRelativePath(backend, f), Linea: i + 1, Texto: linea)))
            .Where(l => BloqueoEnSql().IsMatch(l.Texto))
            .Select(l => $"{l.Archivo}:{l.Linea}")
            .ToList();
        aMano.ShouldBeEmpty("Los bloqueos de filas se toman con BloqueoViaje (primero el conductor, después el viaje).");
    }

    [GeneratedRegex(@"""[^""\n]*\b(FOR\s+(NO\s+KEY\s+UPDATE|UPDATE|KEY\s+SHARE|SHARE)|LOCK\s+TABLE)\b")]
    private static partial Regex BloqueoEnSql();

    [Fact]
    public async Task Reevaluar_SinTomarAntesConductorYViaje_Falla()
    {
        var e = await ViajeListoParaAprobarAsync();
        var error = await Should.ThrowAsync<InvalidOperationException>(() => Sembrador.EnScopeAsync(_fabrica, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            await using var tx = await db.Database.BeginTransactionAsync();
            // Como si una operación tomara el viaje a mano, sin el conductor.
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM viajes WHERE id = {e.ViajeId} FOR UPDATE");
            return await sp.GetRequiredService<IReevaluadorAlertas>().ReevaluarAsync(e.ViajeId);
        }));
        error.Message.ShouldContain("BloqueoViaje");
    }

    [Fact]
    public async Task BloqueoViaje_TomaConductorYDespuesViaje_YNoDejaTomarOtroConductor()
    {
        var e = await ViajeListoParaAprobarAsync();
        var otro = await ConductorAsync();
        await Sembrador.EnScopeAsync(_fabrica, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var bloqueo = sp.GetRequiredService<BloqueoViaje>();
            await Should.ThrowAsync<InvalidOperationException>(() => bloqueo.TomarViajeAsync(e.ViajeId)); // sin transacción
            await using var tx = await db.Database.BeginTransactionAsync();
            (await bloqueo.TomarViajeAsync(e.ViajeId)).ShouldBe(e.ConductorId);
            bloqueo.TieneConductor(e.ConductorId).ShouldBeTrue();
            bloqueo.TieneViaje(e.ViajeId).ShouldBeTrue();
            // Un viaje de otro conductor no se toma.
            (await bloqueo.TomarAsync(e.ConductorId, [int.MaxValue]))!.ShouldNotContain(int.MaxValue);
            await Should.ThrowAsync<InvalidOperationException>(() => bloqueo.TomarConductorAsync(otro.Id));
            await tx.RollbackAsync();
            // En otra transacción no queda nada tomado.
            await using var tx2 = await db.Database.BeginTransactionAsync();
            bloqueo.TieneViaje(e.ViajeId).ShouldBeFalse();
            return true;
        });
    }

    // ------------------------------------------------------------------ H36

    [Theory]
    [InlineData("aceptar")]
    [InlineData("justificar")]
    [InlineData("anular")]
    [InlineData("traslado")]
    public async Task H36_AprobarPrimeroYLaOtraDespues_200Y409_YElSaldoCuadra(string operacion)
    {
        var (a, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        var (b, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (a)
        using (b)
        {
            var e = await ViajeListoParaAprobarAsync(a);
            var saldoAntes = await SaldoAsync(e.ConductorId);

            var (aprobacion, otra) = await EnOrdenAsync(e.ConductorId, () => AprobarAsync(a, e.ViajeId), () => Operacion(operacion, b, e));

            aprobacion.StatusCode.ShouldBe(HttpStatusCode.OK, await aprobacion.Content.ReadAsStringAsync());
            otra.StatusCode.ShouldBe(HttpStatusCode.Conflict, await otra.Content.ReadAsStringAsync());
            (await otra.JsonAsync()).GetProperty("title").GetString().ShouldBe("Viaje ya aprobado");
            await SaldoCoherenteAsync(a, e.ViajeId);
            // El cierre es lo único que se movió en la cuenta, y por el saldo de la conciliación.
            (await SaldoAsync(e.ConductorId)).ShouldBe(saldoAntes + (await ViajeAsync(e.ViajeId)).SaldoViaje!.Value);
        }
    }

    [Theory]
    [InlineData("aceptar")]
    [InlineData("justificar")]
    [InlineData("anular")]
    [InlineData("traslado")]
    public async Task H36_LaOtraPrimeroYAprobarDespues_LaAprobacionLaIncluye(string operacion)
    {
        var (a, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        var (b, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (a)
        using (b)
        {
            var e = await ViajeListoParaAprobarAsync(a);
            var (otra, aprobacion) = await EnOrdenAsync(e.ConductorId, () => Operacion(operacion, b, e), () => AprobarAsync(a, e.ViajeId));

            ((int)otra.StatusCode).ShouldBeLessThan(300, await otra.Content.ReadAsStringAsync());
            // La operación pudo abrir una alerta: entonces la aprobación pide decidirla (422). Nunca cierra sin ella.
            aprobacion.StatusCode.ShouldBeOneOf(HttpStatusCode.OK, HttpStatusCode.UnprocessableEntity);
            if (aprobacion.StatusCode != HttpStatusCode.OK) await AprobacionPruebas.AprobarOkAsync(a, e.ViajeId, _fabrica);
            await SaldoCoherenteAsync(a, e.ViajeId);
        }
    }

    // ------------------------------------------------------------------ H37

    [Fact]
    public async Task H37_SoporteQueLlegaMientrasSeAprueba_SeRechazaComoTardioConA15YAviso()
    {
        var (a, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (a)
        {
            var e = await ViajeListoParaAprobarAsync(a);
            var item = SoporteDeLaApp(e, 40_000m);

            var (aprobacion, _) = await EnOrdenAsync(e.ConductorId, () => AprobarAsync(a, e.ViajeId), async () =>
            {
                await CicloAsync();
                return new HttpResponseMessage(HttpStatusCode.OK);
            });

            aprobacion.StatusCode.ShouldBe(HttpStatusCode.OK, await aprobacion.Content.ReadAsStringAsync());
            (await DbAsync(db => db.Soportes.AnyAsync(s => s.SpItemId == item))).ShouldBeFalse();
            var campos = _sitio.Campos(ListaSitio.Soportes, item);
            campos[CamposSp.EstadoSistema].ShouldBe("Rechazado");
            campos[CamposSp.MotivoRechazo].ShouldBe("El viaje ya fue aprobado y no recibe más soportes.");
            (await DbAsync(db => db.AlertasViaje.CountAsync(x => x.ViajeId == e.ViajeId && x.Clave == $"A15:sp:{item}"))).ShouldBe(1);
            await SaldoCoherenteAsync(a, e.ViajeId);
        }
    }

    /// <summary>
    /// H38: un interbloqueo forzado (otra transacción tiene el viaje en KEY SHARE y después pide al
    /// conductor, que la sincronización ya tomó) cancela la sincronización del soporte. Es transitorio:
    /// el delta no avanza, no se detiene el elemento y el soporte entra en el siguiente ciclo.
    /// </summary>
    [Fact]
    public async Task H38_InterbloqueoAlSincronizar_EsTransitorio_YElSoporteEntraEnElSiguienteCiclo()
    {
        var e = await ViajeListoParaAprobarAsync();
        await CicloAsync(); // consume los ecos de lo publicado
        var item = SoporteDeLaApp(e, 40_000m);

        await using var conexion = new NpgsqlConnection(_fabrica.CadenaConexion);
        await conexion.OpenAsync();
        await using var transaccion = await conexion.BeginTransactionAsync();
        async Task Ejecutar(string sql)
        {
            await using var cmd = new NpgsqlCommand(sql, conexion, transaccion);
            await cmd.ExecuteNonQueryAsync();
        }
        // Que la víctima sea siempre la sincronización: esta conexión tarda más en revisar el interbloqueo.
        await Ejecutar("SET LOCAL deadlock_timeout = '10s'");
        await Ejecutar($"SELECT 1 FROM viajes WHERE id = {e.ViajeId} FOR KEY SHARE");
        var ciclo = CicloAsync();
        await EsperarDetenidasAsync(1, ciclo);
        await Ejecutar($"SELECT 1 FROM conductores WHERE id = {e.ConductorId} FOR UPDATE"); // espera hasta que cancelan a la otra
        await transaccion.CommitAsync();
        var primero = await ciclo;

        var soportes = primero.Listas.Single(l => l.Lista == ListaSitio.Soportes);
        soportes.UltimoError.ShouldNotBeNull();
        soportes.UltimoError!.ShouldContain("40P01");
        soportes.DeltaAvanzado.ShouldBeFalse();
        (await DbAsync(db => db.Soportes.AnyAsync(s => s.SpItemId == item))).ShouldBeFalse();
        (await DbAsync(db => db.ElementosDetenidosSharePoint.AnyAsync(d => d.SpItemId == item && d.Lista == "Soportes"))).ShouldBeFalse();

        await CicloAsync();
        (await DbAsync(db => db.Soportes.AnyAsync(s => s.SpItemId == item))).ShouldBeTrue();
    }

    [Fact]
    public async Task H37_ElementoQueCambiaMientrasEsperaElBloqueo_NoSeGuardaYEntraEnElSiguienteCiclo()
    {
        var e = await ViajeListoParaAprobarAsync();
        // Un ciclo más consume los ecos de lo publicado: el siguiente solo se detiene en el soporte nuevo.
        await CicloAsync();
        var item = SoporteDeLaApp(e, 40_000m);

        ResultadoSincronizacion? primero = null;
        await using (var retenido = await RetenerConductorAsync(e.ConductorId))
        {
            var ciclo = CicloAsync();
            await EsperarDetenidasAsync(1, ciclo);
            // El conductor cambia la nota después de que se descargaron los adjuntos.
            _sitio.EditarComo(ListaSitio.Soportes, item, new Dictionary<string, object?> { [CamposSp.Nota] = "Nota corregida" }, e.Oid);
            await retenido.SoltarAsync();
            primero = await ciclo;
        }

        var soportes = primero.Listas.Single(l => l.Lista == ListaSitio.Soportes);
        soportes.DeltaAvanzado.ShouldBeFalse();
        (await DbAsync(db => db.Soportes.AnyAsync(s => s.SpItemId == item))).ShouldBeFalse();
        (await DbAsync(db => db.Auditoria.CountAsync(x => x.Accion == AccionesAuditoria.ErrorSincronizacionSharePoint && x.EntidadId == item.ToString())))
            .ShouldBe(0, "Un cambio durante la sincronización es transitorio: va al log, no a la auditoría.");

        await CicloAsync();
        (await DbAsync(db => db.Soportes.Where(s => s.SpItemId == item).Select(s => s.Nota).SingleAsync())).ShouldBe("Nota corregida");
    }

    // ------------------------------------------------------------------ operación 14 y lectura

    [Fact]
    public async Task EdicionDeUnSoporteConElViajeAprobado_ArchivosComoEvidenciaConA15YAviso_SinCambiarElSaldo()
    {
        var (a, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (a)
        {
            var e = await ViajeListoParaAprobarAsync(a);
            (await Operacion("aceptar", a, e)).StatusCode.ShouldBe(HttpStatusCode.OK);
            await AprobacionPruebas.AprobarOkAsync(a, e.ViajeId, _fabrica);
            var antes = await ViajeAsync(e.ViajeId);
            var saldoAntes = await SaldoAsync(e.ConductorId);
            var archivosAntes = await DbAsync(db => db.SoporteArchivos.CountAsync(x => x.SoporteId == e.SoporteId));

            _sitio.Adjuntar(ListaSitio.Soportes, e.SoporteItem, "otra.jpg", Jpeg(), e.Oid);
            _sitio.EditarComo(ListaSitio.Soportes, e.SoporteItem, new Dictionary<string, object?> { [CamposSp.ValorConductor] = 90_000m }, e.Oid);
            await CicloAsync();

            var soporte = await DbAsync(db => db.Soportes.AsNoTracking().SingleAsync(s => s.Id == e.SoporteId));
            soporte.EditadoTrasAprobacion.ShouldBeTrue();
            soporte.EditadoDespuesDeEnviar.ShouldBeTrue();
            soporte.ValorConductor.ShouldBe(18_700m);
            soporte.ValorAceptado.ShouldBe(18_700m);
            soporte.Estado.ShouldBe(EstadoSoporte.Aceptado);
            (await DbAsync(db => db.SoporteArchivos.CountAsync(x => x.SoporteId == e.SoporteId))).ShouldBe(archivosAntes + 1);
            (await ViajeAsync(e.ViajeId)).SaldoViaje.ShouldBe(antes.SaldoViaje);
            (await SaldoAsync(e.ConductorId)).ShouldBe(saldoAntes);
            (await DbAsync(db => db.AlertasViaje.CountAsync(x => x.ViajeId == e.ViajeId && x.Codigo == "A15" && x.SoporteId == e.SoporteId
                && x.Clave.StartsWith($"A15:ed:{e.SoporteItem}:")))).ShouldBe(1);
            // La publicación del mismo ciclo le deja el aviso al conductor.
            _sitio.Campos(ListaSitio.Soportes, e.SoporteItem)[CamposSp.MotivoRechazo].ShouldBe(TextosConductor.AvisoEdicionTrasAprobacion);
        }
    }

    [Fact]
    public async Task Lectura_NoLeeSoportesDeUnViajeYaAprobado()
    {
        var (a, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (a)
        {
            var e = await ViajeListoParaAprobarAsync(a);
            (await Operacion("aceptar", a, e)).StatusCode.ShouldBe(HttpStatusCode.OK);
            await AprobacionPruebas.AprobarOkAsync(a, e.ViajeId, _fabrica);
            // Un soporte que quedó Recibido (p. ej. sin leer cuando se aprobó).
            var id = await DbAsync(async db =>
            {
                var s = new LogisticaBackend.Domain.Entities.Soporte
                {
                    ViajeId = e.ViajeId, SpItemId = Random.Shared.Next(50_000_000, 60_000_000), Tipo = TipoSoporte.FacturaElectronica,
                    ValorConductor = 1_000m, CategoriaConductor = "PEAJES", Estado = EstadoSoporte.Recibido,
                };
                db.Soportes.Add(s);
                await db.SaveChangesAsync();
                return s.Id;
            });
            await Sembrador.EnScopeAsync(_fabrica, sp => sp.GetRequiredService<LogisticaBackend.Services.LecturaSoportes.LectorSoportes>().LeerPendientesAsync(50));
            (await DbAsync(db => db.Soportes.Where(s => s.Id == id).Select(s => s.Estado).SingleAsync())).ShouldBe(EstadoSoporte.Recibido);
        }
    }

    // ------------------------------------------------------------------ estrés

    /// <summary>
    /// Aprobar, aceptar un soporte, registrar un traslado, un pago y la ingesta de un soporte nuevo, todo
    /// a la vez sobre el mismo conductor, muchas veces. Nunca un interbloqueo (40P01) ni un 5xx; el saldo
    /// de cada cierre es el de su conciliación, la cuenta encadena bien y ningún soporte entra en un
    /// viaje ya cerrado sin A15.
    /// </summary>
    [Fact]
    public async Task Estres_AprobarAceptarTrasladoPagoEIngestaALaVez_SinInterbloqueosYConSaldosQueCuadran()
    {
        const int Vueltas = 15;
        var inicio = DateTime.UtcNow;
        var clientes = new List<ClienteApi>();
        for (var i = 0; i < 4; i++) clientes.Add((await Sembrador.SesionAsync(_fabrica, Roles.Administrador)).Cliente);
        var (aprueba, acepta, traslada, paga) = (clientes[0], clientes[1], clientes[2], clientes[3]);
        var conductor = await ConductorAsync();
        var respuestas = new ConcurrentBag<(string Op, HttpStatusCode Estado, string Cuerpo)>();
        var erroresSincronizacion = new ConcurrentBag<string>();

        async Task Registrar(string op, Func<Task<HttpResponseMessage>> accion)
        {
            var r = await accion();
            respuestas.Add((op, r.StatusCode, await r.Content.ReadAsStringAsync()));
        }

        try
        {
            for (var vuelta = 0; vuelta < Vueltas; vuelta++)
            {
                var e = await ViajeListoParaAprobarAsync(aprueba, conductor);
                var item = SoporteDeLaApp(e, 7_000m);
                foreach (var c in clientes) await c.PedirTokenCsrfAsync();

                await Task.WhenAll(
                    Registrar("aprobar", () => AprobarAsync(aprueba, e.ViajeId)),
                    Registrar("aceptar", () => Operacion("aceptar", acepta, e)),
                    Registrar("traslado", () => Operacion("traslado", traslada, e)),
                    Registrar("pago", () => paga.PostAsync($"/api/conductores/{e.ConductorId}/pagos",
                        new { viajeId = (int?)null, tipo = "PagoEmpresa", valor = 1_000m, fecha = "2026-11-10", medio = "Transferencia", nota = "Estrés" })),
                    Task.Run(async () =>
                    {
                        foreach (var l in (await CicloAsync()).Listas)
                            if (l.UltimoError is { } error) erroresSincronizacion.Add(error);
                    }));

                // Si la carrera dejó el viaje sin aprobar (una alerta nueva, por ejemplo), se aprueba en serie para la vuelta siguiente.
                if ((await ViajeAsync(e.ViajeId)).Estado is not (EstadoViaje.Aprobado or EstadoViaje.Saldado))
                    await AprobacionPruebas.AprobarOkAsync(aprueba, e.ViajeId, _fabrica);
                await CicloAsync();

                await SaldoCoherenteAsync(aprueba, e.ViajeId);
                var viaje = await ViajeAsync(e.ViajeId);
                // Ningún soporte entra en el viaje después del cierre.
                (await DbAsync(db => db.Soportes.CountAsync(s => s.ViajeId == e.ViajeId && s.RecibidoEn > viaje.AprobadoEn))).ShouldBe(0);
                // El soporte de la carrera entró antes del cierre o se rechazó como tardío, con A15.
                if (!await DbAsync(db => db.Soportes.AnyAsync(s => s.SpItemId == item)))
                {
                    _sitio.Campos(ListaSitio.Soportes, item)[CamposSp.EstadoSistema].ShouldBe("Rechazado");
                    (await DbAsync(db => db.AlertasViaje.CountAsync(x => x.ViajeId == e.ViajeId && x.Clave == $"A15:sp:{item}"))).ShouldBe(1);
                }
            }
        }
        finally
        {
            foreach (var c in clientes) c.Dispose();
        }

        respuestas.Where(r => (int)r.Estado >= 500).Select(r => $"{r.Op}: {(int)r.Estado} {r.Cuerpo}").ShouldBeEmpty();
        erroresSincronizacion.Where(EsInterbloqueo).ShouldBeEmpty();
        (await DbAsync(db => db.Auditoria.Where(x => x.FechaUtc >= inicio && x.Accion == AccionesAuditoria.ErrorSincronizacionSharePoint)
            .Select(x => x.Detalle).ToListAsync())).Where(d => EsInterbloqueo(d ?? "")).ShouldBeEmpty();
        respuestas.Count(r => r.Op == "pago" && r.Estado == HttpStatusCode.Created).ShouldBe(Vueltas);

        // La cuenta encadena: cada saldo resultante es el anterior más el movimiento, sin huecos.
        var movimientos = await DbAsync(db => db.MovimientosSaldo.AsNoTracking().Where(m => m.ConductorId == conductor.Id).OrderBy(m => m.Id).ToListAsync());
        var saldo = 0m;
        foreach (var m in movimientos)
        {
            saldo += m.Valor;
            m.SaldoResultante.ShouldBe(saldo, $"Movimiento {m.Id} ({m.Tipo})");
        }
        // Un cierre por viaje, igual al saldo del viaje.
        var cierres = movimientos.Where(m => m.Tipo == TipoMovimientoSaldo.CierreViaje).ToList();
        cierres.Count.ShouldBe(Vueltas);
        foreach (var cierre in cierres) cierre.Valor.ShouldBe((await ViajeAsync(cierre.ViajeId!.Value)).SaldoViaje!.Value);
    }

    private static bool EsInterbloqueo(string texto) =>
        texto.Contains("40P01", StringComparison.Ordinal) || texto.Contains("deadlock", StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ escenario

    private sealed record ConductorSp(int Id, Guid Oid);

    private sealed record Escenario(int ConductorId, Guid Oid, int ViajeId, int ViajeItem, int SoporteId, int SoporteItem, uint SoporteVersion, int JustificacionId);

    private async Task<ConductorSp> ConductorAsync()
    {
        var oid = Guid.NewGuid();
        var id = await DbAsync(async db =>
        {
            var c = new Conductor
            {
                Codigo = $"B{Random.Shared.Next(1_000_000, 9_999_999)}", NombreCompleto = "CONDUCTOR ORDEN BLOQUEO",
                Cedula = Random.Shared.Next(100_000_000, 999_999_999).ToString(), EntraObjectId = oid, CuentaMicrosoft = "conductor.bloqueo@ejemplo.com",
            };
            db.Conductores.Add(c);
            await db.SaveChangesAsync();
            return c.Id;
        });
        return new ConductorSp(id, oid);
    }

    private async Task<Escenario> ViajeListoParaAprobarAsync(ClienteApi? admin = null, ConductorSp? conductor = null)
    {
        var propio = admin is null;
        admin ??= (await Sembrador.SesionAsync(_fabrica, Roles.Administrador)).Cliente;
        try
        {
            conductor ??= await ConductorAsync();
            var viajeItem = _sitio.CrearComo(conductor.Oid, ListaSitio.Viajes, new Dictionary<string, object?> { [CamposSp.EstadoApp] = CamposSp.EstadoAppAbierto });
            var placa = $"{string.Concat(Enumerable.Range(0, 3).Select(_ => (char)('A' + Random.Shared.Next(26))))}{Random.Shared.Next(0, 1000):000}";
            var viajeId = await DbAsync(async db =>
            {
                var viaje = new Viaje
                {
                    ConductorId = conductor.Id, Vehiculo = new Vehiculo { Placa = placa, Tipo = "Tractomula" },
                    Origen = "BOGOTA", Destino = "MEDELLIN", Cliente = "CLIENTE BLOQUEO", Flete = 3_000_000m,
                    FechaInicio = new DateOnly(2026, 11, 1), ModoLiquidacion = ModoLiquidacion.Soportes, Estado = EstadoViaje.EnRevision,
                    SpItemId = viajeItem,
                };
                viaje.Traslados.Add(new Traslado { Fecha = new DateOnly(2026, 11, 1), Valor = 1_000m, Medio = MedioTraslado.Transferencia });
                db.Viajes.Add(viaje);
                await db.SaveChangesAsync();
                var planilla = new PlanillaViaje
                {
                    ViajeId = viaje.Id, Placa = placa, Conductor = "CONDUCTOR ORDEN BLOQUEO", Origen = "BOGOTA", Destino = "MEDELLIN",
                    FechaInicial = new DateOnly(2026, 11, 1), FechaFinal = new DateOnly(2026, 11, 5),
                    Flete = 3_000_000m, Anticipo = 1_000m, TotalGastos = 68_700m, TotalGastosDeclarado = 68_700m, EstadoRevision = EstadoRevision.Aprobado,
                };
                planilla.Gastos.Add(new GastoDetalle { Concepto = "PEAJES", ConceptoCanonico = "PEAJES", Valor = 18_700m, Orden = 1 });
                planilla.Gastos.Add(new GastoDetalle { Concepto = "PARQUEO", ConceptoCanonico = "PARQUEO", Valor = 50_000m, Orden = 2 });
                db.Planillas.Add(planilla);
                await db.SaveChangesAsync();
                return viaje.Id;
            });

            // El soporte llega desde la app (recibo informal: se lee sin Azure) y queda Leído.
            var soporteItem = _sitio.CrearComo(conductor.Oid, ListaSitio.Soportes, CamposSoporte(viajeItem, 18_700m));
            _sitio.Adjuntar(ListaSitio.Soportes, soporteItem, "peaje.jpg", Jpeg(), conductor.Oid);
            await CicloAsync();
            var soporteId = await DbAsync(db => db.Soportes.Where(s => s.SpItemId == soporteItem).Select(s => s.Id).SingleAsync());

            var r = await admin.PostAsync($"/api/viajes/{viajeId}/justificaciones", new { categoria = "PARQUEO", valor = 10_000m, texto = "Parqueadero sin factura." });
            r.StatusCode.ShouldBe(HttpStatusCode.Created, await r.Content.ReadAsStringAsync());
            var justificacionId = await DbAsync(db => db.JustificacionesSinSoporte.Where(j => j.ViajeId == viajeId).Select(j => j.Id).SingleAsync());

            await AprobacionPruebas.ReevaluarAsync(_fabrica, viajeId);
            await AprobacionPruebas.DecidirTodasAsync(admin, viajeId);
            var soporte = await DbAsync(db => db.Soportes.AsNoTracking().SingleAsync(s => s.Id == soporteId));
            soporte.Estado.ShouldBe(EstadoSoporte.Leido);
            return new Escenario(conductor.Id, conductor.Oid, viajeId, viajeItem, soporteId, soporteItem, soporte.Version, justificacionId);
        }
        finally
        {
            if (propio) admin.Dispose();
        }
    }

    private int SoporteDeLaApp(Escenario e, decimal valor)
    {
        var item = _sitio.CrearComo(e.Oid, ListaSitio.Soportes, CamposSoporte(e.ViajeItem, valor));
        _sitio.Adjuntar(ListaSitio.Soportes, item, "recibo.jpg", Jpeg(), e.Oid);
        return item;
    }

    private static Dictionary<string, object?> CamposSoporte(int viajeItem, decimal valor) => new()
    {
        [CamposSp.ViajeLookupId] = viajeItem,
        [CamposSp.Tipo] = "ReciboInformal",
        [CamposSp.ValorConductor] = valor,
        [CamposSp.Categoria] = "PEAJES",
        [CamposSp.Nota] = "Peaje",
        [CamposSp.NombreVendedor] = "VENDEDOR",
        [CamposSp.DocumentoVendedor] = "123",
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

    private static Task<HttpResponseMessage> AprobarAsync(ClienteApi c, int viajeId) =>
        c.PostAsync($"/api/viajes/{viajeId}/aprobar", new { justificacion = "Aprobado en la prueba de bloqueos." });

    private static Task<HttpResponseMessage> Operacion(string operacion, ClienteApi c, Escenario e) => operacion switch
    {
        "aceptar" => c.PostAsync($"/api/soportes/{e.SoporteId}/aceptar",
            new { valorAceptado = 18_700m, justificacion = "Recibo revisado.", version = e.SoporteVersion }),
        "justificar" => c.PostAsync($"/api/viajes/{e.ViajeId}/justificaciones", new { categoria = "PARQUEO", valor = 5_000m, texto = "Otro parqueadero." }),
        "anular" => c.PostAsync($"/api/viajes/{e.ViajeId}/justificaciones/{e.JustificacionId}/anular", new { motivo = "Llegó la factura." }),
        "traslado" => c.PostAsync($"/api/viajes/{e.ViajeId}/traslados", new { fecha = "2026-11-02", valor = 50_000m, medio = "Transferencia" }),
        _ => throw new ArgumentOutOfRangeException(nameof(operacion)),
    };

    // ------------------------------------------------------------------ orden forzado

    /// <summary>
    /// Retiene la fila del conductor en otra conexión; <paramref name="primera"/> queda esperando en
    /// ella, después <paramref name="segunda"/>, y al soltar pasan en ese orden.
    /// </summary>
    private async Task<(HttpResponseMessage Primera, HttpResponseMessage Segunda)> EnOrdenAsync(
        int conductorId, Func<Task<HttpResponseMessage>> primera, Func<Task<HttpResponseMessage>> segunda)
    {
        await using var retenido = await RetenerConductorAsync(conductorId);
        var t1 = primera();
        await EsperarDetenidasAsync(1, t1);
        var t2 = segunda();
        await EsperarDetenidasAsync(2, t1, t2);
        await retenido.SoltarAsync();
        return (await t1, await t2);
    }

    private sealed class Retenido(NpgsqlConnection conexion, NpgsqlTransaction transaccion) : IAsyncDisposable
    {
        private bool _soltado;

        public async Task SoltarAsync()
        {
            if (_soltado) return;
            _soltado = true;
            await transaccion.CommitAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await SoltarAsync();
            await conexion.DisposeAsync();
        }
    }

    private async Task<Retenido> RetenerConductorAsync(int conductorId)
    {
        var conexion = new NpgsqlConnection(_fabrica.CadenaConexion);
        await conexion.OpenAsync();
        var transaccion = await conexion.BeginTransactionAsync();
        await using var cmd = new NpgsqlCommand($"SELECT 1 FROM conductores WHERE id = {conductorId} FOR UPDATE", conexion, transaccion);
        await cmd.ExecuteNonQueryAsync();
        return new Retenido(conexion, transaccion);
    }

    /// <summary>Espera a que <paramref name="cuantas"/> conexiones de esta base estén detenidas en un bloqueo.</summary>
    private async Task EsperarDetenidasAsync(int cuantas, params Task[] enCurso)
    {
        await using var conexion = new NpgsqlConnection(_fabrica.CadenaConexion);
        await conexion.OpenAsync();
        var limite = DateTime.UtcNow.AddSeconds(15);
        while (true)
        {
            await using var cmd = new NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'", conexion);
            if ((long)(await cmd.ExecuteScalarAsync())! >= cuantas) return;
            if (enCurso.FirstOrDefault(t => t.IsCompleted) is { } terminada)
            {
                await terminada; // si falló, que se vea por qué
                throw new InvalidOperationException("Una operación terminó sin esperar el bloqueo del conductor.");
            }
            if (DateTime.UtcNow > limite) throw new TimeoutException($"No hay {cuantas} operaciones detenidas en un bloqueo.");
            await Task.Delay(20);
        }
    }

    // ------------------------------------------------------------------ consultas

    private Task<ResultadoSincronizacion> CicloAsync() =>
        Sembrador.EnScopeAsync(_fabrica, sp => sp.GetRequiredService<SincronizadorSharePoint>().EjecutarCicloAsync());

    private Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> consulta) =>
        Sembrador.EnScopeAsync(_fabrica, sp => consulta(sp.GetRequiredService<AppDbContext>()));

    private Task<Viaje> ViajeAsync(int viajeId) => DbAsync(db => db.Viajes.AsNoTracking().SingleAsync(v => v.Id == viajeId));

    private Task<decimal> SaldoAsync(int conductorId) => DbAsync(async db =>
        await db.MovimientosSaldo.Where(m => m.ConductorId == conductorId).OrderByDescending(m => m.Id)
            .Select(m => (decimal?)m.SaldoResultante).FirstOrDefaultAsync() ?? 0m);

    /// <summary>El saldo con que se cerró el viaje es el de su conciliación (lo que queda en el expediente).</summary>
    private async Task SaldoCoherenteAsync(ClienteApi admin, int viajeId)
    {
        var viaje = await ViajeAsync(viajeId);
        viaje.Estado.ShouldBeOneOf(EstadoViaje.Aprobado, EstadoViaje.Saldado);
        var conciliacion = await (await admin.GetAsync($"/api/viajes/{viajeId}/conciliacion")).JsonAsync();
        viaje.SaldoViaje.ShouldBe(conciliacion.GetProperty("saldoViajeCalculado").GetDecimal(), "saldo del cierre frente a la conciliación");
        var cierre = await DbAsync(db => db.MovimientosSaldo.Where(m => m.ViajeId == viajeId && m.Tipo == TipoMovimientoSaldo.CierreViaje)
            .OrderByDescending(m => m.Id).Select(m => m.Valor).FirstAsync());
        cierre.ShouldBe(viaje.SaldoViaje!.Value);
    }
}
