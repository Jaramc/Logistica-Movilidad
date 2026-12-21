using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Tests.Integracion.Infraestructura;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Shouldly;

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
        // Con SQL directo: el modelo actual tiene columnas que en este punto de la historia no existen.
        await db.Database.ExecuteSqlRawAsync(@"
            INSERT INTO conductores (codigo, nombre_completo, cedula) VALUES ('CMIG01', 'CONDUCTOR PRUEBA MIGRACION', '1234567');
            INSERT INTO vehiculos (placa, tipo) VALUES ('MIG101', 'Tractomula');
            INSERT INTO viajes (conductor_id, vehiculo_id, origen, destino, cliente, fecha_inicio, estado, sp_item_id)
                SELECT c.id, v.id, 'BOGOTA', 'CALI', 'CLIENTE PRUEBA', DATE '2026-11-01', 'Abierto', 501
                FROM conductores c, vehiculos v WHERE c.codigo = 'CMIG01' AND v.placa = 'MIG101';
            INSERT INTO soportes (viaje_id, sp_item_id, tipo, valor_conductor, recibido_en, estado, fuente_lectura, snapshot_original)
                SELECT id, 601, 'FacturaElectronica', 60000, now(), 'Leido', 'Ninguna', '{{}}' FROM viajes WHERE sp_item_id = 501;");
        var viaje = new { Id = await db.Database.SqlQuery<int>($"SELECT id AS \"Value\" FROM viajes WHERE sp_item_id = 501").SingleAsync() };
        var soporte = new { Id = await db.Database.SqlQuery<int>($"SELECT id AS \"Value\" FROM soportes WHERE sp_item_id = 601").SingleAsync() };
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

    [Fact]
    public async Task CargaDesdeOficina_ConservaLosSoportesYViajesDeLaApp()
    {
        const string antes = "20261212045849_FotoPerfil";
        var baseDeDatos = "migracion_carga_" + Guid.NewGuid().ToString("N")[..8];
        await using (var admin = new NpgsqlConnection(postgres.CadenaConexion("logistica_pruebas")))
        {
            await admin.OpenAsync();
            await using var crear = new NpgsqlCommand($"CREATE DATABASE {baseDeDatos}", admin);
            await crear.ExecuteNonQueryAsync();
        }
        var opciones = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(postgres.CadenaConexion(baseDeDatos)).Options;
        await using var db = new AppDbContext(opciones);
        await db.GetService<IMigrator>().MigrateAsync(antes);

        // Un viaje de la app con su soporte, y uno del panel, como estaban antes de la migración.
        await db.Database.ExecuteSqlRawAsync(@"
            INSERT INTO conductores (codigo, nombre_completo, cedula) VALUES ('CMIG02', 'CONDUCTOR PRUEBA MIGRACION', '7654321');
            INSERT INTO vehiculos (placa, tipo) VALUES ('MIG202', 'Tractomula'), ('MIG203', 'Tractomula');
            INSERT INTO viajes (conductor_id, vehiculo_id, origen, destino, cliente, fecha_inicio, estado, sp_item_id, modo_liquidacion)
                SELECT c.id, v.id, 'BOGOTA', 'CALI', 'CLIENTE PRUEBA', DATE '2026-11-01', 'Abierto', 701, 'Soportes'
                FROM conductores c, vehiculos v WHERE c.codigo = 'CMIG02' AND v.placa = 'MIG202';
            INSERT INTO viajes (conductor_id, vehiculo_id, origen, destino, cliente, fecha_inicio, estado, modo_liquidacion)
                SELECT c.id, v.id, 'CALI', 'BOGOTA', 'CLIENTE PRUEBA', DATE '2026-10-01', 'Saldado', 'Planilla'
                FROM conductores c, vehiculos v WHERE c.codigo = 'CMIG02' AND v.placa = 'MIG203';
            INSERT INTO soportes (viaje_id, sp_item_id, tipo, valor_conductor, recibido_en, estado, fuente_lectura, snapshot_original)
                SELECT id, 801, 'FacturaElectronica', 60000, now(), 'Leido', 'Ninguna', '{{}}' FROM viajes WHERE sp_item_id = 701;");

        await db.GetService<IMigrator>().MigrateAsync();

        var soporte = await db.Soportes.AsNoTracking().SingleAsync(s => s.SpItemId == 801);
        soporte.Origen.ShouldBe(OrigenSoporte.AppConductor);
        soporte.CanalRecepcion.ShouldBeNull();
        soporte.CargadoPorUsuarioId.ShouldBeNull();
        soporte.BorradoEn.ShouldBeNull();
        soporte.ValorConductor.ShouldBe(60_000m);
        (await db.Viajes.AsNoTracking().SingleAsync(v => v.SpItemId == 701)).CanalCreacion.ShouldBe(CanalCreacionViaje.AppConductor);
        (await db.Viajes.AsNoTracking().SingleAsync(v => v.SpItemId == null && v.Origen == "CALI")).CanalCreacion.ShouldBe(CanalCreacionViaje.Panel);

        // Un soporte de la app con canal de la oficina no cabe (restricción). Sin elemento de SharePoint sí: así
        // llegan los de la app web (AppConductores). Y dos soportes de la oficina sin elemento también caben (el
        // índice único solo cubre los que tienen sp_item_id).
        var viajeId = await db.Viajes.Where(v => v.SpItemId == 701).Select(v => v.Id).SingleAsync();
        await Should.ThrowAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($@"
            INSERT INTO soportes (viaje_id, tipo, valor_conductor, recibido_en, estado, fuente_lectura, snapshot_original, canal_recepcion)
            VALUES ({viajeId}, 'ReciboPOS', 1000, now(), 'Recibido', 'Ninguna', '{{}}', 'WhatsApp')"));
        await db.Database.ExecuteSqlInterpolatedAsync($@"
            INSERT INTO soportes (viaje_id, tipo, valor_conductor, recibido_en, estado, fuente_lectura, snapshot_original)
            VALUES ({viajeId}, 'ReciboPOS', 1000, now(), 'Recibido', 'Ninguna', '{{}}')");
        var cuenta = new Usuario { UserName = "m@pruebas.co", Email = "m@pruebas.co", NombreCompleto = "MIGRACION" };
        db.Users.Add(cuenta);
        await db.SaveChangesAsync();
        var usuario = cuenta.Id;
        for (var i = 0; i < 2; i++)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($@"
                INSERT INTO soportes (viaje_id, tipo, valor_conductor, recibido_en, estado, fuente_lectura, snapshot_original,
                    origen, canal_recepcion, cargado_por_usuario_id, cargado_en)
                VALUES ({viajeId}, 'ReciboPOS', 1000, now(), 'Recibido', 'Ninguna', '{{}}', 'CargadoPorOficina', 'WhatsApp', {usuario}, now())");
        }
        (await db.Soportes.CountAsync(s => s.ViajeId == viajeId && s.SpItemId == null && s.Origen == OrigenSoporte.CargadoPorOficina)).ShouldBe(2);
    }
}
