using LogisticaBackend.Data;
using LogisticaBackend.Data.Configurations;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Tests.Integracion.Infraestructura;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;

namespace LogisticaBackend.Tests.Integracion;

using Soporte = LogisticaBackend.Domain.Entities.Soporte;

/// <summary>Bloque 3 de la fase 2: restricciones de la bandeja de soportes e inmutabilidad de soporte_archivos.</summary>
[Collection(ColeccionIntegracion.Nombre)]
public class BandejaSoportesIntegracionTests
{
    private readonly FabricaApi _fabrica;

    public BandejaSoportesIntegracionTests(PostgresFixture postgres) => _fabrica = Fabricas.Principal(postgres);

    private static int SpId() => Random.Shared.Next(1, int.MaxValue);
    private static string Sha() => Convert.ToHexStringLower(Guid.NewGuid().ToByteArray()) + Convert.ToHexStringLower(Guid.NewGuid().ToByteArray());

    private static async Task<(Conductor Conductor, Viaje Viaje)> SembrarViajeAsync(AppDbContext db)
    {
        var sufijo = Random.Shared.Next(100_000, 999_999);
        var letras = string.Concat(Enumerable.Range(0, 3).Select(_ => (char)('A' + Random.Shared.Next(26))));
        var conductor = new Conductor { Codigo = $"B{sufijo}", NombreCompleto = "CONDUCTOR BANDEJA", Cedula = Random.Shared.Next(100_000_000, 999_999_999).ToString() };
        var vehiculo = new Vehiculo { Placa = $"{letras}{sufijo % 1000:000}" };
        db.AddRange(conductor, vehiculo);
        await db.SaveChangesAsync();
        var viaje = new Viaje
        {
            ConductorId = conductor.Id, VehiculoId = vehiculo.Id, Origen = "ORIGEN", Destino = "DESTINO", Cliente = "CLIENTE",
            FechaInicio = new DateOnly(2026, 11, 1), FechaFin = new DateOnly(2026, 11, 2), Estado = EstadoViaje.Aprobado,
        };
        db.Viajes.Add(viaje);
        await db.SaveChangesAsync();
        return (conductor, viaje);
    }

    private static Soporte NuevoSoporte(int viajeId, int? spItemId = null) => new()
    {
        ViajeId = viajeId, SpItemId = spItemId ?? SpId(), Tipo = TipoSoporte.TiquetePeaje, ValorConductor = 12_000m,
        SnapshotOriginal = """{"ValorConductor":12000}""",
    };

    private static SoporteArchivo NuevoArchivo(int? soporteId, int? viajeId, string? sha = null) => new()
    {
        SoporteId = soporteId, ViajeId = viajeId, NombreArchivo = "foto.jpg", ContentType = "image/jpeg",
        TamanoBytes = 1234, Sha256 = sha ?? Sha(), RutaAlmacen = "C01/1/x.jpg",
    };

    /// <summary>Ejecuta la acción en un scope nuevo y devuelve el nombre de la restricción que la base rechazó.</summary>
    private async Task<string?> RestriccionVioladaAsync(Func<AppDbContext, Task> accion)
    {
        var ex = await Should.ThrowAsync<DbUpdateException>(() => Sembrador.EnScopeAsync(_fabrica, async sp =>
        {
            await accion(sp.GetRequiredService<AppDbContext>());
            return 0;
        }));
        return ex.InnerException.ShouldBeOfType<PostgresException>().ConstraintName;
    }

    [Fact]
    public async Task Soporte_SnapshotSeGuardaComoJsonb()
    {
        var (soporteId, tipo) = await Sembrador.EnScopeAsync(_fabrica, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var (_, viaje) = await SembrarViajeAsync(db);
            var soporte = NuevoSoporte(viaje.Id);
            db.Soportes.Add(soporte);
            await db.SaveChangesAsync();
            var tipoColumna = await db.Database.SqlQuery<string>(
                $"SELECT jsonb_typeof(snapshot_original) AS \"Value\" FROM soportes WHERE id = {soporte.Id}").SingleAsync();
            return (soporte.Id, tipoColumna);
        });
        soporteId.ShouldBeGreaterThan(0);
        tipo.ShouldBe("object");
    }

    [Fact]
    public async Task Soporte_SpItemIdRepetido_Rechazado()
    {
        var sp = SpId();
        (await RestriccionVioladaAsync(async db =>
        {
            var (_, viaje) = await SembrarViajeAsync(db);
            db.Soportes.Add(NuevoSoporte(viaje.Id, sp));
            await db.SaveChangesAsync();
            db.Soportes.Add(NuevoSoporte(viaje.Id, sp));
            await db.SaveChangesAsync();
        })).ShouldBe(RestriccionesBandeja.SoporteSpItemIdUnico);
    }

    [Fact]
    public async Task Soporte_AceptadoSinValor_Rechazado() =>
        (await RestriccionVioladaAsync(async db =>
        {
            var (_, viaje) = await SembrarViajeAsync(db);
            var s = NuevoSoporte(viaje.Id);
            s.Estado = EstadoSoporte.Aceptado;
            db.Soportes.Add(s);
            await db.SaveChangesAsync();
        })).ShouldBe(RestriccionesBandeja.SoporteAceptadoConValor);

    [Fact]
    public async Task Soporte_RechazadoSinMotivo_Rechazado() =>
        (await RestriccionVioladaAsync(async db =>
        {
            var (_, viaje) = await SembrarViajeAsync(db);
            var s = NuevoSoporte(viaje.Id);
            s.Estado = EstadoSoporte.Rechazado;
            db.Soportes.Add(s);
            await db.SaveChangesAsync();
        })).ShouldBe(RestriccionesBandeja.SoporteRechazadoConMotivo);

    [Fact]
    public async Task Soporte_ValorNegativo_Rechazado() =>
        (await RestriccionVioladaAsync(async db =>
        {
            var (_, viaje) = await SembrarViajeAsync(db);
            var s = NuevoSoporte(viaje.Id);
            s.ValorConductor = -1m;
            db.Soportes.Add(s);
            await db.SaveChangesAsync();
        })).ShouldBe(RestriccionesBandeja.SoporteValoresNoNegativos);

    [Fact]
    public async Task Archivo_SinDuenoOConDosDuenos_Rechazado()
    {
        (await RestriccionVioladaAsync(async db =>
        {
            db.SoporteArchivos.Add(NuevoArchivo(null, null));
            await db.SaveChangesAsync();
        })).ShouldBe(RestriccionesBandeja.ArchivoUnDueno);

        (await RestriccionVioladaAsync(async db =>
        {
            var (_, viaje) = await SembrarViajeAsync(db);
            var s = NuevoSoporte(viaje.Id);
            db.Soportes.Add(s);
            await db.SaveChangesAsync();
            db.SoporteArchivos.Add(NuevoArchivo(s.Id, viaje.Id));
            await db.SaveChangesAsync();
        })).ShouldBe(RestriccionesBandeja.ArchivoUnDueno);
    }

    [Fact]
    public async Task Archivo_Sha256MalFormado_Rechazado() =>
        (await RestriccionVioladaAsync(async db =>
        {
            var (_, viaje) = await SembrarViajeAsync(db);
            db.SoporteArchivos.Add(NuevoArchivo(null, viaje.Id, sha: new string('Z', 64)));
            await db.SaveChangesAsync();
        })).ShouldBe(RestriccionesBandeja.ArchivoSha256Formato);

    [Fact]
    public async Task Archivo_MismoHashMismoSoporte_Rechazado_EnOtroSoporte_Permitido()
    {
        var sha = Sha();
        (await RestriccionVioladaAsync(async db =>
        {
            var (_, viaje) = await SembrarViajeAsync(db);
            var uno = NuevoSoporte(viaje.Id);
            var dos = NuevoSoporte(viaje.Id);
            db.Soportes.AddRange(uno, dos);
            await db.SaveChangesAsync();
            // La foto repetida en otro soporte se permite (el bloque 6 la marca).
            db.SoporteArchivos.AddRange(NuevoArchivo(uno.Id, null, sha), NuevoArchivo(dos.Id, null, sha));
            await db.SaveChangesAsync();
            db.SoporteArchivos.Add(NuevoArchivo(uno.Id, null, sha));
            await db.SaveChangesAsync();
        })).ShouldBe(RestriccionesBandeja.ArchivoSoporteHashUnico);
    }

    [Fact]
    public async Task Archivo_EsDeSoloInsercion()
    {
        var archivoId = await Sembrador.EnScopeAsync(_fabrica, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var (_, viaje) = await SembrarViajeAsync(db);
            var archivo = NuevoArchivo(null, viaje.Id);
            db.SoporteArchivos.Add(archivo);
            await db.SaveChangesAsync();
            return archivo.Id;
        });

        foreach (var sql in new[]
        {
            $"UPDATE soporte_archivos SET nombre_archivo = 'otro.jpg' WHERE id = {archivoId}",
            $"DELETE FROM soporte_archivos WHERE id = {archivoId}",
            "TRUNCATE soporte_archivos",
        })
        {
            var ex = await Should.ThrowAsync<PostgresException>(() => Sembrador.EnScopeAsync(_fabrica, sp =>
                sp.GetRequiredService<AppDbContext>().Database.ExecuteSqlRawAsync(sql)));
            ex.MessageText.ShouldContain("solo inserción");
        }

        (await Sembrador.EnScopeAsync(_fabrica, sp => sp.GetRequiredService<AppDbContext>().SoporteArchivos
            .Where(a => a.Id == archivoId).Select(a => a.NombreArchivo).SingleAsync())).ShouldBe("foto.jpg");
    }

    [Fact]
    public async Task Reporte_SpItemIdRepetido_Y_AtendidoSinRespuesta_Rechazados()
    {
        var sp = SpId();
        (await RestriccionVioladaAsync(async db =>
        {
            var (conductor, _) = await SembrarViajeAsync(db);
            db.ReportesConductor.Add(new ReporteConductor { ConductorId = conductor.Id, SpItemId = sp, Tipo = TipoReporteConductor.Otro });
            await db.SaveChangesAsync();
            db.ReportesConductor.Add(new ReporteConductor { ConductorId = conductor.Id, SpItemId = sp, Tipo = TipoReporteConductor.Otro });
            await db.SaveChangesAsync();
        })).ShouldBe(RestriccionesBandeja.ReporteSpItemIdUnico);

        (await RestriccionVioladaAsync(async db =>
        {
            var (conductor, _) = await SembrarViajeAsync(db);
            db.ReportesConductor.Add(new ReporteConductor
            {
                ConductorId = conductor.Id, SpItemId = SpId(), Tipo = TipoReporteConductor.TrasladoFaltante, Estado = EstadoReporteConductor.Atendido,
            });
            await db.SaveChangesAsync();
        })).ShouldBe(RestriccionesBandeja.ReporteAtendidoConRespuesta);
    }

    [Fact]
    public async Task Perfil_UnoPorConductor() =>
        (await RestriccionVioladaAsync(async db =>
        {
            var (conductor, _) = await SembrarViajeAsync(db);
            db.PerfilesSharePoint.Add(new PerfilSharePoint { ConductorId = conductor.Id, SpItemId = SpId() });
            await db.SaveChangesAsync();
            db.PerfilesSharePoint.Add(new PerfilSharePoint { ConductorId = conductor.Id, SpItemId = SpId() });
            await db.SaveChangesAsync();
        })).ShouldBe(RestriccionesBandeja.PerfilConductorUnico);

    [Fact]
    public async Task SyncEstado_Y_Outbox_SeGuardan()
    {
        var lista = $"Prueba{Random.Shared.Next(1000, 9999)}";
        var pendientes = await Sembrador.EnScopeAsync(_fabrica, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var (conductor, _) = await SembrarViajeAsync(db);
            db.SyncEstados.Add(new SyncEstado { Lista = lista, DeltaLink = "https://graph.microsoft.com/v1.0/delta?token=abc" });
            db.PublicacionesPendientes.Add(new PublicacionPendiente { ConductorId = conductor.Id, Motivo = "Prueba" });
            await db.SaveChangesAsync();
            return await db.PublicacionesPendientes.CountAsync(p => p.ConductorId == conductor.Id && p.PublicadoEn == null);
        });
        pendientes.ShouldBe(1);
    }
}
