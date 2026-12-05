using System.Net;
using LogisticaBackend.Auth;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Domain.Services;
using LogisticaBackend.Services;
using LogisticaBackend.SharePoint;
using LogisticaBackend.SharePoint.Sincronizacion;
using LogisticaBackend.Tests.Integracion.Infraestructura;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SoporteViaje = LogisticaBackend.Domain.Entities.Soporte;

namespace LogisticaBackend.Tests.Integracion;

/// <summary>
/// Fase 3, bloque 7: la auditoría va en la transacción de la operación. Si la operación falla después
/// de auditar, no queda auditoría; si la auditoría falla, la operación no se confirma; y cada grupo
/// deja su auditoría cuando sale bien.
/// </summary>
[Collection(ColeccionIntegracion.Nombre)]
public class AuditoriaTransaccionalTests
{
    private readonly PostgresFixture _postgres;
    private readonly FabricaApi _fabrica;

    public AuditoriaTransaccionalTests(PostgresFixture postgres)
    {
        _postgres = postgres;
        _fabrica = Fabricas.Principal(postgres);
    }

    private static int _siguientePlaca = Random.Shared.Next(0, 900);
    private static int _siguienteSpItem = Random.Shared.Next(6_000_000, 7_000_000);

    private Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> consulta, FabricaApi? fabrica = null) =>
        Sembrador.EnScopeAsync(fabrica ?? _fabrica, sp => consulta(sp.GetRequiredService<AppDbContext>()));

    private async Task<(int ViajeId, int ConductorId)> ViajeSoportesAsync()
    {
        var placa = "AUD" + (Interlocked.Increment(ref _siguientePlaca) % 900 + 100);
        return await DbAsync(async db =>
        {
            var viaje = new Viaje
            {
                Conductor = new Conductor { Codigo = "A" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), NombreCompleto = "CONDUCTOR PRUEBA AUDITORIA", Cedula = Random.Shared.Next(100_000_000, 999_999_999).ToString() },
                Vehiculo = new Vehiculo { Placa = placa, Tipo = "Tractomula" },
                Origen = "BOGOTA", Destino = "CALI", Cliente = "CLIENTE PRUEBA", Flete = 1_000_000m, FechaInicio = new DateOnly(2026, 6, 13),
                ModoLiquidacion = ModoLiquidacion.Soportes, SpItemId = Interlocked.Increment(ref _siguienteSpItem),
            };
            db.Viajes.Add(viaje);
            await db.SaveChangesAsync();
            return (viaje.Id, viaje.ConductorId);
        });
    }

    private static object Traslado() => new { fecha = "2026-06-14", valor = 100_000m, medio = "Transferencia" };

    // ------------------------------------------------------------ fallas

    /// <summary>Reevaluador que falla después de que la operación ya guardó sus cambios y su auditoría.</summary>
    private sealed class ReevaluadorQueFalla(AppDbContext db) : IReevaluadorAlertas
    {
        public Task<IReadOnlyList<CambioAlerta>> ReevaluarAsync(int viajeId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Falla después de auditar.");
        public Task RegistrarEventoAsync(int viajeId, AlertaEvaluada alerta, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public async Task<bool> EnTransaccionAsync(int viajeId, Func<Task<bool>> operacion, CancellationToken cancellationToken = default)
        {
            await using var transaccion = await db.Database.BeginTransactionAsync(cancellationToken);
            await operacion(); // guarda el traslado y su auditoría
            throw new InvalidOperationException("Falla después de auditar.");
        }
    }

    /// <summary>Auditoría que no se puede guardar (la acción pasa del largo de la columna).</summary>
    private sealed class AuditoriaQueFalla(AppDbContext db, TimeProvider reloj) : IAuditoriaService
    {
        public void Registrar(string accion, bool exito, Guid? usuarioId = null, string? entidad = null, string? entidadId = null, object? detalle = null) =>
            db.Auditoria.Add(Crear(new string('X', 80), exito, usuarioId, entidad, entidadId, detalle));
        public Task RegistrarAparteAsync(string accion, bool exito, Guid? usuarioId = null, string? entidad = null, string? entidadId = null,
            object? detalle = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public RegistroAuditoria Crear(string accion, bool exito, Guid? usuarioId = null, string? entidad = null, string? entidadId = null, object? detalle = null) =>
            new() { FechaUtc = reloj.GetUtcNow().UtcDateTime, Accion = accion, Exito = exito, UsuarioId = usuarioId, Entidad = entidad, EntidadId = entidadId };
    }

    [Fact]
    public async Task OperacionQueFallaDespuesDeAuditar_NoDejaAuditoria()
    {
        var (viajeId, _) = await ViajeSoportesAsync();
        await using var conFalla = _fabrica.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddScoped<IReevaluadorAlertas, ReevaluadorQueFalla>()));
        var (admin, _) = await Sembrador.SesionAsync(conFalla, Roles.Administrador);
        using (admin)
        {
            (await admin.PostAsync($"/api/viajes/{viajeId}/traslados", Traslado())).StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        }
        (await DbAsync(db => db.Traslados.CountAsync(t => t.ViajeId == viajeId))).ShouldBe(0);
        (await DbAsync(db => db.Auditoria.CountAsync(a => a.Accion == AccionesAuditoria.TrasladoRegistrado
            && db.Traslados.Any(t => t.ViajeId == viajeId && a.EntidadId == t.Id.ToString())))).ShouldBe(0);
        (await DbAsync(db => db.Auditoria.CountAsync(a => a.Accion == AccionesAuditoria.TrasladoRegistrado && a.FechaUtc > DateTime.UtcNow.AddMinutes(-1)
            && a.Detalle != null && EF.Functions.JsonContains(a.Detalle, "{\"viajeId\": " + viajeId + "}")))).ShouldBe(0);
    }

    [Fact]
    public async Task AuditoriaQueFalla_LaOperacionNoSeConfirma()
    {
        var (viajeId, conductorId) = await ViajeSoportesAsync();
        await using var conFalla = _fabrica.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddScoped<IAuditoriaService, AuditoriaQueFalla>()));
        var (admin, _) = await Sembrador.SesionAsync(conFalla, Roles.Administrador);
        using (admin)
        {
            // Con transacción explícita (traslado) y con un solo SaveChanges (actualizar el conductor).
            (await admin.PostAsync($"/api/viajes/{viajeId}/traslados", Traslado())).StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
            (await admin.PutAsync($"/api/conductores/{conductorId}", new { nombreCompleto = "NOMBRE QUE NO DEBE QUEDAR" })).StatusCode
                .ShouldBe(HttpStatusCode.InternalServerError);
            // Y en la cuenta (pago).
            (await admin.PostAsync($"/api/conductores/{conductorId}/pagos", new { tipo = "DescuentoNomina", valor = 1_000m, fecha = "2026-06-14" }))
                .StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        }
        (await DbAsync(db => db.Traslados.CountAsync(t => t.ViajeId == viajeId))).ShouldBe(0);
        (await DbAsync(db => db.Conductores.Where(c => c.Id == conductorId).Select(c => c.NombreCompleto).SingleAsync())).ShouldBe("CONDUCTOR PRUEBA AUDITORIA");
        (await DbAsync(db => db.PagosSaldo.CountAsync(p => p.ConductorId == conductorId))).ShouldBe(0);
        (await DbAsync(db => db.MovimientosSaldo.CountAsync(m => m.ConductorId == conductorId))).ShouldBe(0);
    }

    // ------------------------------------------------------------ un caso por grupo
    // Cada grupo se hace dos veces: normal (queda la auditoría) y con una auditoría que no se puede
    // guardar (la operación tampoco queda). Si las dos van en la misma transacción, no puede quedar
    // una sin la otra. (Comparar el xmin de las filas no sirve: EF Core abre un savepoint en cada
    // SaveChanges y PostgreSQL le da a esas filas el id de la subtransacción.)

    private WebApplicationFactory<Program> ConAuditoriaQueFalla(FabricaApi? fabrica = null) =>
        (fabrica ?? _fabrica).WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddScoped<IAuditoriaService, AuditoriaQueFalla>()));

    private Task<int> AuditoriasAsync(string accion, string entidadId, FabricaApi? fabrica = null) =>
        DbAsync(db => db.Auditoria.CountAsync(a => a.Accion == accion && a.EntidadId == entidadId), fabrica);

    [Fact]
    public async Task Cuenta_Pago()
    {
        var (_, conductorId) = await ViajeSoportesAsync();
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            (await admin.PostAsync($"/api/conductores/{conductorId}/pagos", new { tipo = "DescuentoNomina", valor = 1_000m, fecha = "2026-06-14" }))
                .StatusCode.ShouldBeOneOf(HttpStatusCode.OK, HttpStatusCode.Created);
        }
        var pagoId = await DbAsync(db => db.PagosSaldo.Where(p => p.ConductorId == conductorId).Select(p => p.Id).SingleAsync());
        (await AuditoriasAsync(AccionesAuditoria.PagoRegistrado, pagoId.ToString())).ShouldBe(1);
        // Con la auditoría que falla: ver AuditoriaQueFalla_LaOperacionNoSeConfirma (pago, traslado y conductor).
    }

    [Fact]
    public async Task Cuenta_SaldoInicialYAjuste()
    {
        var (_, conductorId) = await ViajeSoportesAsync();
        await using (var conFalla = ConAuditoriaQueFalla())
        {
            var (adminFalla, _) = await Sembrador.SesionAsync(conFalla, Roles.Administrador);
            using (adminFalla)
            {
                (await adminFalla.PostAsync($"/api/conductores/{conductorId}/saldo-inicial", new { valor = 10_000m, fechaCorte = "2026-06-01", justificacion = "Saldo de la hoja anterior." }))
                    .StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
                (await adminFalla.PostAsync($"/api/conductores/{conductorId}/ajustes", new { valor = 5_000m, justificacion = "Corrección." }))
                    .StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
            }
        }
        (await DbAsync(db => db.MovimientosSaldo.CountAsync(m => m.ConductorId == conductorId))).ShouldBe(0);

        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            (await admin.PostAsync($"/api/conductores/{conductorId}/saldo-inicial", new { valor = 10_000m, fechaCorte = "2026-06-01", justificacion = "Saldo de la hoja anterior." }))
                .StatusCode.ShouldBeOneOf(HttpStatusCode.OK, HttpStatusCode.Created);
            (await admin.PostAsync($"/api/conductores/{conductorId}/ajustes", new { valor = 5_000m, justificacion = "Corrección." }))
                .StatusCode.ShouldBeOneOf(HttpStatusCode.OK, HttpStatusCode.Created);
        }
        (await AuditoriasAsync(AccionesAuditoria.SaldoInicialRegistrado, conductorId.ToString())).ShouldBe(1);
        (await AuditoriasAsync(AccionesAuditoria.AjusteRegistrado, conductorId.ToString())).ShouldBe(1);
    }

    [Fact]
    public async Task Viajes_CierreYReapertura()
    {
        // Un viaje en modo Planilla, con planilla revisada y traslado: se aprueba sin alertas.
        var placa = "AUD" + (Interlocked.Increment(ref _siguientePlaca) % 900 + 100);
        var viajeId = await DbAsync(async db =>
        {
            var viaje = new Viaje
            {
                Conductor = new Conductor { Codigo = "R" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), NombreCompleto = "CONDUCTOR CIERRE", Cedula = Random.Shared.Next(100_000_000, 999_999_999).ToString() },
                Vehiculo = new Vehiculo { Placa = placa, Tipo = "Tractomula" },
                Origen = "BOGOTA", Destino = "CALI", Cliente = "CLIENTE", Flete = 1_000_000m, FechaInicio = new DateOnly(2026, 6, 13),
            };
            viaje.Traslados.Add(new Traslado { Fecha = new DateOnly(2026, 6, 13), Valor = 100_000m, Medio = MedioTraslado.Transferencia });
            db.Viajes.Add(viaje);
            await db.SaveChangesAsync();
            db.Planillas.Add(new PlanillaViaje
            {
                ViajeId = viaje.Id, Placa = placa, Conductor = "CONDUCTOR CIERRE", FechaInicial = new DateOnly(2026, 6, 13), FechaFinal = new DateOnly(2026, 6, 19),
                TotalGastos = 150_000m, EstadoRevision = EstadoRevision.Aprobado,
            });
            await db.SaveChangesAsync();
            return viaje.Id;
        });
        await using var conFalla = ConAuditoriaQueFalla();
        var (adminFalla, _) = await Sembrador.SesionAsync(conFalla, Roles.Administrador);
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (adminFalla)
        using (admin)
        {
            (await adminFalla.PostAsync($"/api/viajes/{viajeId}/aprobar")).StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
            (await DbAsync(db => db.Viajes.Where(v => v.Id == viajeId).Select(v => v.Estado).SingleAsync())).ShouldBe(EstadoViaje.Abierto);
            (await DbAsync(db => db.MovimientosSaldo.CountAsync(m => m.ViajeId == viajeId))).ShouldBe(0);

            (await admin.PostAsync($"/api/viajes/{viajeId}/aprobar")).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await AuditoriasAsync(AccionesAuditoria.ViajeCerrado, viajeId.ToString())).ShouldBe(1);

            (await adminFalla.PostAsync($"/api/viajes/{viajeId}/reabrir", new { motivo = "Corregir." })).StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
            (await DbAsync(db => db.Viajes.Where(v => v.Id == viajeId).Select(v => v.Estado).SingleAsync())).ShouldBe(EstadoViaje.Aprobado);
            (await DbAsync(db => db.MovimientosSaldo.CountAsync(m => m.ViajeId == viajeId))).ShouldBe(1);

            (await admin.PostAsync($"/api/viajes/{viajeId}/reabrir", new { motivo = "Corregir." })).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await AuditoriasAsync(AccionesAuditoria.ViajeReabierto, viajeId.ToString())).ShouldBe(1);
        }
    }

    [Fact]
    public async Task Viajes_AbrirViaje()
    {
        async Task<(int, int)> CatalogosAsync() => await DbAsync(async db =>
        {
            var c = new Conductor { Codigo = "B" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), NombreCompleto = "CONDUCTOR PANEL", Cedula = Random.Shared.Next(100_000_000, 999_999_999).ToString() };
            var v = new Vehiculo { Placa = "AUD" + (Interlocked.Increment(ref _siguientePlaca) % 900 + 100), Tipo = "Tractomula" };
            db.AddRange(c, v);
            await db.SaveChangesAsync();
            return (c.Id, v.Id);
        });
        object Cuerpo(int c, int v) => new { conductorId = c, vehiculoId = v, origen = "BOGOTA", destino = "CALI", cliente = "CLIENTE", flete = 1m, fechaInicio = "2026-06-13" };

        var (c1, v1) = await CatalogosAsync();
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            var abierto = await admin.PostAsync("/api/viajes", Cuerpo(c1, v1));
            abierto.StatusCode.ShouldBe(HttpStatusCode.Created);
            (await AuditoriasAsync(AccionesAuditoria.ViajeAbierto, (await abierto.JsonAsync()).GetProperty("id").GetInt32().ToString())).ShouldBe(1);
        }

        var (c2, v2) = await CatalogosAsync();
        await using var conFalla = ConAuditoriaQueFalla();
        var (adminFalla, _) = await Sembrador.SesionAsync(conFalla, Roles.Administrador);
        using (adminFalla)
        {
            (await adminFalla.PostAsync("/api/viajes", Cuerpo(c2, v2))).StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        }
        (await DbAsync(db => db.Viajes.CountAsync(v => v.ConductorId == c2))).ShouldBe(0);
    }

    private async Task<(int ViajeId, int SoporteId, uint Version)> ViajeConPlanillaYSoporteAsync()
    {
        var (viajeId, _) = await ViajeSoportesAsync();
        var (soporteId, version) = await DbAsync(async db =>
        {
            db.Planillas.Add(new PlanillaViaje
            {
                ViajeId = viajeId, Placa = "AUD123", Conductor = "CONDUCTOR PRUEBA AUDITORIA", FechaInicial = new DateOnly(2026, 6, 13), FechaFinal = new DateOnly(2026, 6, 19),
                TotalGastos = 150_000m, EstadoRevision = EstadoRevision.Aprobado,
                Gastos = { new GastoDetalle { Concepto = "ACPM", ConceptoCanonico = "ACPM", Valor = 150_000m, Orden = 1 } },
            });
            var s = new SoporteViaje
            {
                ViajeId = viajeId, SpItemId = Interlocked.Increment(ref _siguienteSpItem), Tipo = TipoSoporte.TiquetePeaje, ValorConductor = 100_000m,
                CategoriaConductor = "ACPM", Estado = EstadoSoporte.Leido, ValorLeido = 100_000m,
            };
            db.Soportes.Add(s);
            await db.SaveChangesAsync();
            return (s.Id, s.Version);
        });
        return (viajeId, soporteId, version);
    }

    [Fact]
    public async Task Soportes_AceptarYRechazar()
    {
        var (_, soporteId, version) = await ViajeConPlanillaYSoporteAsync();
        await using (var conFalla = ConAuditoriaQueFalla())
        {
            var (adminFalla, _) = await Sembrador.SesionAsync(conFalla, Roles.Administrador);
            using (adminFalla)
            {
                (await adminFalla.PostAsync($"/api/soportes/{soporteId}/aceptar", new { version })).StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
            }
        }
        (await DbAsync(db => db.Soportes.Where(s => s.Id == soporteId).Select(s => s.Estado).SingleAsync())).ShouldBe(EstadoSoporte.Leido);

        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            (await admin.PostAsync($"/api/soportes/{soporteId}/aceptar", new { version })).StatusCode.ShouldBe(HttpStatusCode.OK);
            var nueva = await DbAsync(db => db.Soportes.Where(s => s.Id == soporteId).Select(s => s.Version).SingleAsync());
            (await admin.PostAsync($"/api/soportes/{soporteId}/rechazar", new { motivo = "No corresponde.", version = nueva })).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
        (await AuditoriasAsync(AccionesAuditoria.SoporteAceptado, soporteId.ToString())).ShouldBe(1);
        (await AuditoriasAsync(AccionesAuditoria.SoporteRechazado, soporteId.ToString())).ShouldBe(1);
    }

    [Fact]
    public async Task Justificaciones_RegistrarYAnular()
    {
        var (viajeId, _, _) = await ViajeConPlanillaYSoporteAsync();
        var cuerpo = new { categoria = "ACPM", valor = 50_000m, texto = "Sin factura." };
        await using (var conFalla = ConAuditoriaQueFalla())
        {
            var (adminFalla, _) = await Sembrador.SesionAsync(conFalla, Roles.Administrador);
            using (adminFalla)
            {
                (await adminFalla.PostAsync($"/api/viajes/{viajeId}/justificaciones", cuerpo)).StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
            }
        }
        (await DbAsync(db => db.JustificacionesSinSoporte.CountAsync(j => j.ViajeId == viajeId))).ShouldBe(0);

        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            (await admin.PostAsync($"/api/viajes/{viajeId}/justificaciones", cuerpo)).StatusCode.ShouldBe(HttpStatusCode.Created);
            var id = await DbAsync(db => db.JustificacionesSinSoporte.Where(j => j.ViajeId == viajeId).Select(j => j.Id).SingleAsync());
            (await admin.PostAsync($"/api/viajes/{viajeId}/justificaciones/{id}/anular", new { motivo = "Apareció la factura." })).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
        (await AuditoriasAsync(AccionesAuditoria.JustificacionRegistrada, viajeId.ToString())).ShouldBe(1);
        (await AuditoriasAsync(AccionesAuditoria.JustificacionAnulada, viajeId.ToString())).ShouldBe(1);
    }

    [Fact]
    public async Task Planilla_Guardar()
    {
        object Cuerpo(int viajeId) => new
        {
            viajeId, origen = "BOGOTA", destino = "CALI", fechaInicial = "2026-06-13", fechaFinal = "2026-06-19", flete = 1_000_000m, anticipo = 0m,
            gastos = new[] { new { concepto = "ACPM", valor = 10_000m } },
        };
        var (conFallaViaje, _) = await ViajeSoportesAsync();
        await using (var conFalla = ConAuditoriaQueFalla())
        {
            var (adminFalla, _) = await Sembrador.SesionAsync(conFalla, Roles.Administrador);
            using (adminFalla)
            {
                (await adminFalla.PostAsync("/api/planillas", Cuerpo(conFallaViaje))).StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
            }
        }
        (await DbAsync(db => db.Planillas.CountAsync(p => p.ViajeId == conFallaViaje))).ShouldBe(0);
        (await DbAsync(db => db.Viajes.Where(v => v.Id == conFallaViaje).Select(v => v.Estado).SingleAsync())).ShouldBe(EstadoViaje.Abierto);

        var (viajeId, _) = await ViajeSoportesAsync();
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            (await admin.PostAsync("/api/planillas", Cuerpo(viajeId))).StatusCode.ShouldBe(HttpStatusCode.Created);
        }
        var planillaId = await DbAsync(db => db.Planillas.Where(p => p.ViajeId == viajeId).Select(p => p.Id).SingleAsync());
        (await AuditoriasAsync(AccionesAuditoria.PlanillaGuardada, planillaId.ToString())).ShouldBe(1);
    }

    [Fact]
    public async Task Catalogos_ConductorCuentaMicrosoftVehiculoYUsuario()
    {
        var nombreConductor = "CONDUCTOR CATALOGO " + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        object NuevoConductor() => new { codigo = "C" + Guid.NewGuid().ToString("N")[..9].ToUpperInvariant(), nombreCompleto = nombreConductor, cedula = Random.Shared.Next(100_000_000, 999_999_999).ToString() };
        object NuevoVehiculo() => new { placa = "AUD" + (Interlocked.Increment(ref _siguientePlaca) % 900 + 100), tipo = "Tractomula" };
        var correoFalla = $"u{Guid.NewGuid():N}@ejemplo.com";

        var (_, conductorId) = await ViajeSoportesAsync();
        var oid = Guid.NewGuid();
        await using (var conFalla = ConAuditoriaQueFalla())
        {
            var (adminFalla, _) = await Sembrador.SesionAsync(conFalla, Roles.Administrador);
            using (adminFalla)
            {
                var conductor = NuevoConductor();
                (await adminFalla.PostAsync("/api/conductores", conductor)).StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
                (await adminFalla.PutAsync($"/api/conductores/{conductorId}/cuenta-microsoft", new { entraObjectId = oid, cuentaMicrosoft = "falla@ejemplo.com" }))
                    .StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
                var vehiculo = NuevoVehiculo();
                (await adminFalla.PostAsync("/api/vehiculos", vehiculo)).StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
                (await adminFalla.PostAsync("/api/usuarios", new { email = correoFalla, nombreCompleto = "Usuario Que No Queda", rol = "Consulta" }))
                    .StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
            }
        }
        (await DbAsync(db => db.Conductores.CountAsync(c => c.NombreCompleto == nombreConductor))).ShouldBe(0);
        (await DbAsync(db => db.Conductores.Where(c => c.Id == conductorId).Select(c => c.EntraObjectId).SingleAsync())).ShouldBeNull();
        (await DbAsync(db => db.Users.CountAsync(u => u.Email == correoFalla))).ShouldBe(0);

        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            var creado = await (await admin.PostAsync("/api/conductores", NuevoConductor())).JsonAsync();
            var nuevoId = creado.GetProperty("id").GetInt32();
            (await AuditoriasAsync(AccionesAuditoria.ConductorCreado, nuevoId.ToString())).ShouldBe(1);

            (await admin.PutAsync($"/api/conductores/{conductorId}/cuenta-microsoft", new { entraObjectId = oid, cuentaMicrosoft = "catalogo@ejemplo.com" }))
                .StatusCode.ShouldBe(HttpStatusCode.OK);
            (await AuditoriasAsync(AccionesAuditoria.CuentaMicrosoftVinculada, conductorId.ToString())).ShouldBe(1);

            var vehiculoId = (await (await admin.PostAsync("/api/vehiculos", NuevoVehiculo())).JsonAsync()).GetProperty("id").GetInt32();
            (await AuditoriasAsync(AccionesAuditoria.VehiculoCreado, vehiculoId.ToString())).ShouldBe(1);

            var usuario = await admin.PostAsync("/api/usuarios", new { email = $"u{Guid.NewGuid():N}@ejemplo.com", nombreCompleto = "Usuario De Prueba", rol = "Consulta" });
            usuario.StatusCode.ShouldBe(HttpStatusCode.Created, await usuario.Content.ReadAsStringAsync());
            var usuarioId = (await usuario.JsonAsync()).GetProperty("usuario").GetProperty("id").GetGuid();
            (await AuditoriasAsync(AccionesAuditoria.UsuarioCreado, usuarioId.ToString())).ShouldBe(1);
        }
    }

    [Fact]
    public async Task Reportes_Atender()
    {
        var (_, conductorId) = await ViajeSoportesAsync();
        async Task<(int, uint)> ReporteAsync() => await DbAsync(async db =>
        {
            var r = new ReporteConductor { ConductorId = conductorId, SpItemId = Interlocked.Increment(ref _siguienteSpItem), Tipo = TipoReporteConductor.Otro, Estado = EstadoReporteConductor.Pendiente, CreadoEn = DateTime.UtcNow };
            db.ReportesConductor.Add(r);
            await db.SaveChangesAsync();
            return (r.Id, r.Version);
        });
        var (r1, v1) = await ReporteAsync();
        await using (var conFalla = ConAuditoriaQueFalla())
        {
            var (adminFalla, _) = await Sembrador.SesionAsync(conFalla, Roles.Administrador);
            using (adminFalla)
            {
                (await adminFalla.PostAsync($"/api/reportes-conductores/{r1}/responder", new { respuesta = "Revisado.", version = v1 })).StatusCode
                    .ShouldBe(HttpStatusCode.InternalServerError);
            }
        }
        (await DbAsync(db => db.ReportesConductor.Where(r => r.Id == r1).Select(r => r.Estado).SingleAsync())).ShouldBe(EstadoReporteConductor.Pendiente);

        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            (await admin.PostAsync($"/api/reportes-conductores/{r1}/responder", new { respuesta = "Revisado.", version = v1 })).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
        (await AuditoriasAsync(AccionesAuditoria.ReporteConductorAtendido, r1.ToString())).ShouldBe(1);
    }

    [Fact]
    public async Task Ingesta_ReporteDelConductor()
    {
        var sharepoint = Fabricas.SharePoint(_postgres);
        async Task<Guid> ConductorAsync()
        {
            var oid = Guid.NewGuid();
            await DbAsync(async db =>
            {
                db.Conductores.Add(new Conductor
                {
                    Codigo = "I" + Random.Shared.Next(1_000_000, 9_999_999), NombreCompleto = "CONDUCTOR INGESTA", Cedula = Random.Shared.Next(100_000_000, 999_999_999).ToString(),
                    EntraObjectId = oid,
                });
                return await db.SaveChangesAsync();
            }, sharepoint);
            return oid;
        }

        // Con la auditoría que falla, la transacción del elemento se revierte: el reporte no queda. En una
        // base propia: otra fábrica trae otro falso de SharePoint y su deltaLink no le sirve al principal.
        await using (var propia = new FabricaApi(_postgres, "logistica_auditoria_ingesta"))
        await using (var conFalla = ConAuditoriaQueFalla(propia))
        {
            var oidFalla = Guid.NewGuid();
            await DbAsync(async db =>
            {
                db.Conductores.Add(new Conductor
                {
                    Codigo = "I" + Random.Shared.Next(1_000_000, 9_999_999), NombreCompleto = "CONDUCTOR INGESTA", Cedula = Random.Shared.Next(100_000_000, 999_999_999).ToString(),
                    EntraObjectId = oidFalla,
                });
                return await db.SaveChangesAsync();
            }, propia);
            var sitioFalla = conFalla.Services.GetRequiredService<SitioViajesFalso>();
            var itemFalla = sitioFalla.CrearComo(oidFalla, ListaSitio.Reportes, new Dictionary<string, object?> { [CamposSp.Tipo] = "Otro", [CamposSp.Nota] = "Prueba." });
            var resultado = await Sembrador.EnScopeAsync(conFalla, sp => sp.GetRequiredService<SincronizadorSharePoint>().EjecutarCicloAsync());
            resultado.Ejecutado.ShouldBeTrue();
            var reportes = resultado.Listas.Single(l => l.Lista == ListaSitio.Reportes);
            reportes.ConError.ShouldBe(1); // el elemento falló al guardar la auditoría y su transacción se revirtió
            (await DbAsync(db => db.ReportesConductor.CountAsync(r => r.SpItemId == itemFalla), propia)).ShouldBe(0);
        }

        var oid = await ConductorAsync();
        var sitio = sharepoint.Services.GetRequiredService<SitioViajesFalso>();
        sitio.FallarProximas(0);
        var item = sitio.CrearComo(oid, ListaSitio.Reportes, new Dictionary<string, object?> { [CamposSp.Tipo] = "Otro", [CamposSp.Nota] = "Prueba." });
        await Sembrador.EnScopeAsync(sharepoint, sp => sp.GetRequiredService<SincronizadorSharePoint>().EjecutarCicloAsync());
        var reporteId = await DbAsync(db => db.ReportesConductor.Where(r => r.SpItemId == item).Select(r => r.Id).SingleAsync(), sharepoint);
        (await AuditoriasAsync(AccionesAuditoria.ReporteConductorRecibido, reporteId.ToString(), sharepoint)).ShouldBe(1);
    }

    [Fact]
    public async Task Excepciones_SeGuardanAparte_AunqueLaOperacionNoSeHaga()
    {
        // Un inicio de sesión fallido queda auditado aunque no haya ninguna operación que confirmar.
        var usuario = await Sembrador.CrearUsuarioAsync(_fabrica, Roles.Consulta);
        var cliente = new ClienteApi(_fabrica);
        using (cliente)
        {
            (await cliente.PostAsync("/api/auth/login", new { email = usuario.Email, password = "clave equivocada de verdad" })).StatusCode
                .ShouldBe(HttpStatusCode.Unauthorized);
        }
        (await DbAsync(db => db.Auditoria.CountAsync(a => a.Accion == AccionesAuditoria.LoginFallido && a.EntidadId == usuario.Id.ToString()))).ShouldBe(1);
    }
}
