using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Tests.Integracion.Infraestructura;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Shouldly;
using SoporteViaje = LogisticaBackend.Domain.Entities.Soporte;

namespace LogisticaBackend.Tests.Integracion;

/// <summary>
/// Fase 3, bloque 2 (c): las marcas de la fase 2 pasan a alertas en estado Resuelta y la tabla
/// soporte_marcas desaparece. Corre las migraciones paso a paso en una base de datos propia.
/// </summary>
[Collection(ColeccionIntegracion.Nombre)]
public class MigracionMarcasTests(PostgresFixture postgres)
{
    private const string AntesDeMigrarMarcas = "20261201180733_AlertasDuplicadosYLecturaDoble";

    [Fact]
    public async Task MarcasDeLaFase2_PasanAAlertasResueltas_YLaTablaSeElimina()
    {
        var baseDeDatos = "migracion_marcas_" + Guid.NewGuid().ToString("N")[..8];
        await using (var admin = new NpgsqlConnection(postgres.CadenaConexion("logistica_pruebas")))
        {
            await admin.OpenAsync();
            await using var crear = new NpgsqlCommand($"CREATE DATABASE {baseDeDatos}", admin);
            await crear.ExecuteNonQueryAsync();
        }

        var opciones = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(postgres.CadenaConexion(baseDeDatos)).Options;
        await using var db = new AppDbContext(opciones);
        await db.GetService<IMigrator>().MigrateAsync(AntesDeMigrarMarcas);

        // Un viaje de la app (en modo Planilla, como quedaron los existentes) con un soporte y sus marcas.
        var viaje = new Viaje
        {
            Conductor = new Conductor { Codigo = "CMIG01", NombreCompleto = "CONDUCTOR PRUEBA MIGRACION", Cedula = "1234567" },
            Vehiculo = new Vehiculo { Placa = "MIG101", Tipo = "Tractomula" },
            Origen = "BOGOTA", Destino = "CALI", Cliente = "CLIENTE PRUEBA", FechaInicio = new DateOnly(2026, 11, 1), SpItemId = 501,
        };
        var soporte = new SoporteViaje { Viaje = viaje, SpItemId = 601, Tipo = TipoSoporte.FacturaElectronica, ValorConductor = 60_000m, Estado = EstadoSoporte.Leido };
        db.Soportes.Add(soporte);
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($@"
            INSERT INTO soporte_marcas (soporte_id, tipo, detalle, creada_en) VALUES
            ({soporte.Id}, 'FotoRepetida', 'Misma foto que el soporte #3.', '2026-11-20T10:00:00Z'),
            ({soporte.Id}, 'CufeRepetido', 'Mismo CUFE que el soporte #3.', '2026-11-20T10:00:00Z'),
            ({soporte.Id}, 'FechaFueraDelViaje', 'La factura es del 30/10/2026 y el viaje va del 01/11/2026 a hoy.', '2026-11-20T10:00:00Z'),
            ({soporte.Id}, 'ValorDistinto', 'El conductor escribió $60.000 y se leyó $58.000.', '2026-11-20T10:00:00Z'),
            ({soporte.Id}, 'LecturaFallida', 'No se pudo leer después de 10 intentos.', '2026-11-20T10:00:00Z')");

        await db.GetService<IMigrator>().MigrateAsync();

        var alertas = await db.AlertasViaje.AsNoTracking().Where(a => a.SoporteId == soporte.Id).OrderBy(a => a.Id).ToListAsync();
        alertas.Select(a => a.Codigo).ShouldBe(["A04", "A04", "A06", "A16", "A17"]);
        alertas.ShouldAllBe(a => a.Estado == EstadoAlerta.Resuelta && a.ViajeId == viaje.Id && a.Clave.Contains(":marca:"));
        alertas.Select(a => a.Nivel).ShouldBe([NivelAlerta.Roja, NivelAlerta.Roja, NivelAlerta.Amarilla, NivelAlerta.Amarilla, NivelAlerta.Amarilla]);
        alertas[3].Detalle.ShouldBe($"Soporte #{soporte.Id}: El conductor escribió $60.000 y se leyó $58.000. (marca de la fase 2)");
        alertas[0].CreadaEn.ShouldBe(new DateTime(2026, 11, 20, 10, 0, 0, DateTimeKind.Utc));
        alertas.Select(a => a.ValoresHash).Distinct().Count().ShouldBe(5);

        var tabla = await db.Database.SqlQuery<string?>($"SELECT to_regclass('soporte_marcas')::text AS \"Value\"").SingleAsync();
        tabla.ShouldBeNull();
    }
}
