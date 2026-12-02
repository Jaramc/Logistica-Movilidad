using System.Net;
using System.Security.Cryptography;
using LogisticaBackend.Auth;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Interfaces;
using LogisticaBackend.Services;
using LogisticaBackend.Services.Expedientes;
using LogisticaBackend.Tests.Integracion.Infraestructura;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PdfSharp.Pdf.IO;
using Shouldly;
using SoporteViaje = LogisticaBackend.Domain.Entities.Soporte;

namespace LogisticaBackend.Tests.Integracion;

/// <summary>Fase 3, bloque 4: expediente del viaje al aprobar (JSON, hash, PDF), verificación, reapertura y reintentos.</summary>
[Collection(ColeccionIntegracion.Nombre)]
public class ExpedienteIntegracionTests
{
    private readonly FabricaApi _fabrica;

    public ExpedienteIntegracionTests(PostgresFixture postgres) => _fabrica = Fabricas.Principal(postgres);

    private static int _siguientePlaca = Random.Shared.Next(0, 900);
    private static int _siguienteSpItem = Random.Shared.Next(5_000_000, 6_000_000);

    /// <summary>Viaje de la app con planilla, un traslado y un soporte aceptado con foto JPEG en el almacén.</summary>
    private async Task<(int ViajeId, string ShaFoto)> SembrarAsync(ModoLiquidacion modo = ModoLiquidacion.Soportes)
    {
        var placa = "EXP" + (Interlocked.Increment(ref _siguientePlaca) % 900 + 100);
        return await Sembrador.EnScopeAsync(_fabrica, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var codigo = "E" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
            var viaje = new Viaje
            {
                Conductor = new Conductor { Codigo = codigo, NombreCompleto = "CONDUCTOR PRUEBA EXPEDIENTE", Cedula = Random.Shared.Next(100_000_000, 999_999_999).ToString() },
                Vehiculo = new Vehiculo { Placa = placa, Tipo = "Tractomula" },
                Origen = "BOGOTA", Destino = "CALI", Cliente = "CLIENTE PRUEBA", Flete = 1_000_000m, FechaInicio = new DateOnly(2026, 6, 13),
                FechaFin = new DateOnly(2026, 6, 19), ModoLiquidacion = modo,
                SpItemId = modo == ModoLiquidacion.Soportes ? Interlocked.Increment(ref _siguienteSpItem) : null,
            };
            viaje.Traslados.Add(new Traslado { Fecha = new DateOnly(2026, 6, 13), Valor = 500_000m, Medio = MedioTraslado.Transferencia });
            db.Viajes.Add(viaje);
            await db.SaveChangesAsync();

            var planilla = new PlanillaViaje
            {
                ViajeId = viaje.Id, Placa = placa, Conductor = "CONDUCTOR PRUEBA EXPEDIENTE", FechaInicial = new DateOnly(2026, 6, 13),
                FechaFinal = new DateOnly(2026, 6, 19), Flete = 1_000_000m, Anticipo = 500_000m, TotalGastos = 600_000m,
                TotalGastosDeclarado = 600_000m, EstadoRevision = EstadoRevision.Aprobado,
            };
            planilla.Gastos.Add(new GastoDetalle { Concepto = "PORCENTAJE", ConceptoCanonico = "PORCENTAJE", Valor = 100_000m, Orden = 1 });
            planilla.Gastos.Add(new GastoDetalle { Concepto = "ACPM", ConceptoCanonico = "ACPM", Valor = 500_000m, Orden = 2 });
            db.Planillas.Add(planilla);

            var almacen = sp.GetRequiredService<IAlmacenArchivos>();
            var foto = await almacen.GuardarAsync(codigo, viaje.Id, new MemoryStream(ExpedienteTests.Jpeg(viaje.Id)));
            var soporte = new SoporteViaje
            {
                ViajeId = viaje.Id, SpItemId = Interlocked.Increment(ref _siguienteSpItem), Tipo = TipoSoporte.TiquetePeaje,
                ValorConductor = 500_000m, CategoriaConductor = "ACPM", Estado = EstadoSoporte.Aceptado, ValorLeido = 500_000m, ValorAceptado = 500_000m,
            };
            soporte.Archivos.Add(new SoporteArchivo
            {
                NombreArchivo = "foto.jpg", ContentType = foto.ContentType, TamanoBytes = foto.TamanoBytes, Sha256 = foto.Sha256, RutaAlmacen = foto.RutaRelativa,
            });
            db.Soportes.Add(soporte);
            await db.SaveChangesAsync();
            return (viaje.Id, foto.Sha256);
        });
    }

    private Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> consulta) =>
        Sembrador.EnScopeAsync(_fabrica, sp => consulta(sp.GetRequiredService<AppDbContext>()));

    [Fact]
    public async Task Aprobar_GeneraElExpediente_ElPdfAbreYElJsonVerifica()
    {
        var (viajeId, shaFoto) = await SembrarAsync();
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        var (consulta, _) = await Sembrador.SesionAsync(_fabrica, Roles.Consulta);
        using (admin)
        using (consulta)
        {
            var aprobado = (await AprobacionPruebas.AprobarOkAsync(admin, viajeId, _fabrica)).GetProperty("viaje");
            aprobado.GetProperty("expedientePendiente").GetBoolean().ShouldBeFalse();
            aprobado.GetProperty("expedientes").GetInt32().ShouldBe(1);

            // PDF: abre, tiene páginas, y los mismos encabezados seguros que los archivos de soportes.
            var rPdf = await consulta.GetAsync($"/api/viajes/{viajeId}/expediente.pdf");
            rPdf.StatusCode.ShouldBe(HttpStatusCode.OK);
            rPdf.Content.Headers.ContentType!.MediaType.ShouldBe("application/pdf");
            rPdf.Headers.GetValues("X-Content-Type-Options").ShouldContain("nosniff");
            rPdf.Headers.CacheControl!.NoStore.ShouldBeTrue();
            rPdf.Content.Headers.ContentDisposition!.DispositionType.ShouldBe("inline");
            var pdf = await rPdf.Content.ReadAsByteArrayAsync();
            System.Text.Encoding.ASCII.GetString(pdf, 0, 5).ShouldBe("%PDF-");
            using (var documento = PdfReader.Open(new MemoryStream(pdf), PdfDocumentOpenMode.Import))
            {
                documento.PageCount.ShouldBeGreaterThan(0);
            }

            // JSON: los bytes exactos del hash, con los datos del viaje, el soporte (y su foto) y la aprobación.
            var rJson = await consulta.GetAsync($"/api/viajes/{viajeId}/expediente.json");
            rJson.StatusCode.ShouldBe(HttpStatusCode.OK);
            rJson.Headers.GetValues("X-Content-Type-Options").ShouldContain("nosniff");
            var bytes = await rJson.Content.ReadAsByteArrayAsync();
            var json = System.Text.Encoding.UTF8.GetString(bytes);
            json.ShouldContain($"\"id\":{viajeId},");
            json.ShouldContain(shaFoto);
            json.ShouldContain("\"aprobacion\":");
            json.ShouldContain("\"alertas\":");

            var verificacion = await (await consulta.GetAsync($"/api/viajes/{viajeId}/expediente/verificar")).JsonAsync();
            verificacion.GetProperty("coincide").GetBoolean().ShouldBeTrue();
            verificacion.GetProperty("pdfCoincide").GetBoolean().ShouldBeTrue();
            verificacion.GetProperty("numero").GetInt32().ShouldBe(1);
            verificacion.GetProperty("sha256Guardado").GetString().ShouldBe(Convert.ToHexStringLower(SHA256.HashData(bytes)));
            verificacion.GetProperty("sha256PdfGuardado").GetString().ShouldBe(Convert.ToHexStringLower(SHA256.HashData(pdf)));
        }

        (await DbAsync(db => db.Auditoria.CountAsync(a => a.Accion == AccionesAuditoria.ExpedienteGenerado && a.EntidadId == viajeId.ToString())))
            .ShouldBe(1);
    }

    [Fact]
    public async Task JsonAlterado_NoVerifica_YLaTablaEsDeSoloInsercion()
    {
        var (viajeId, _) = await SembrarAsync();
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            await AprobacionPruebas.AprobarOkAsync(admin, viajeId, _fabrica);

            // Una modificación normal la rechaza el trigger.
            var sql = $"UPDATE expedientes_viaje SET json = json || ' ' WHERE viaje_id = {viajeId}";
            var error = await Should.ThrowAsync<Npgsql.PostgresException>(() => DbAsync(db => db.Database.ExecuteSqlRawAsync(sql)));
            error.Message.ShouldContain("solo inserción");
            await Should.ThrowAsync<Npgsql.PostgresException>(() => DbAsync(db => db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM expedientes_viaje WHERE viaje_id = {viajeId}")));

            // Saltándose el trigger (como haría alguien con acceso directo a la base), la verificación lo detecta.
            await DbAsync(async db =>
            {
                await using var tx = await db.Database.BeginTransactionAsync();
                await db.Database.ExecuteSqlRawAsync("SET LOCAL session_replication_role = replica");
                const string original = "\"saldoViaje\":", alterado = "\"saldoViaje\":1";
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE expedientes_viaje SET json = replace(json, {original}, {alterado}) WHERE viaje_id = {viajeId}");
                await tx.CommitAsync();
                return true;
            });

            var verificacion = await (await admin.GetAsync($"/api/viajes/{viajeId}/expediente/verificar")).JsonAsync();
            verificacion.GetProperty("coincide").GetBoolean().ShouldBeFalse();
            verificacion.GetProperty("sha256Calculado").GetString().ShouldNotBe(verificacion.GetProperty("sha256Guardado").GetString());
        }
    }

    [Fact]
    public async Task ReabrirYAprobarDeNuevo_GeneraOtroYConservaElAnterior()
    {
        var (viajeId, _) = await SembrarAsync();
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            await AprobacionPruebas.AprobarOkAsync(admin, viajeId, _fabrica);
            (await admin.PostAsync($"/api/viajes/{viajeId}/reabrir", new { motivo = "Corregir un traslado." })).StatusCode.ShouldBe(HttpStatusCode.OK);
            var reabierto = await (await admin.GetAsync($"/api/viajes/{viajeId}")).JsonAsync();
            reabierto.GetProperty("expedientePendiente").GetBoolean().ShouldBeFalse();
            reabierto.GetProperty("justificacionAprobacion").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);

            (await admin.PostAsync($"/api/viajes/{viajeId}/traslados", new { fecha = "2026-06-15", valor = 10_000m, medio = "Efectivo" }))
                .StatusCode.ShouldBe(HttpStatusCode.Created);
            await AprobacionPruebas.AprobarOkAsync(admin, viajeId, _fabrica);

            var ultimo = await (await admin.GetAsync($"/api/viajes/{viajeId}/expediente/verificar")).JsonAsync();
            ultimo.GetProperty("numero").GetInt32().ShouldBe(2);
            ultimo.GetProperty("coincide").GetBoolean().ShouldBeTrue();
            var primero = await (await admin.GetAsync($"/api/viajes/{viajeId}/expediente/verificar?numero=1")).JsonAsync();
            primero.GetProperty("numero").GetInt32().ShouldBe(1);
            primero.GetProperty("coincide").GetBoolean().ShouldBeTrue();
            primero.GetProperty("pdfCoincide").GetBoolean().ShouldBeTrue();
            primero.GetProperty("sha256Guardado").GetString().ShouldNotBe(ultimo.GetProperty("sha256Guardado").GetString());

            var json1 = await (await admin.GetAsync($"/api/viajes/{viajeId}/expediente.json?numero=1")).Content.ReadAsStringAsync();
            var json2 = await (await admin.GetAsync($"/api/viajes/{viajeId}/expediente.json")).Content.ReadAsStringAsync();
            json1.ShouldContain("\"numero\":1,");
            json2.ShouldContain("\"numero\":2,");
            json2.ShouldContain("\"valor\":10000");
            (await admin.GetAsync($"/api/viajes/{viajeId}/expediente.pdf?numero=1")).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await admin.GetAsync($"/api/viajes/{viajeId}/expediente.pdf?numero=3")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
        (await DbAsync(db => db.ExpedientesViaje.CountAsync(e => e.ViajeId == viajeId))).ShouldBe(2);
    }

    /// <summary>Un expediente que siempre falla, para simular un error al generarlo.</summary>
    private sealed class ExpedienteQueFalla : IExpedienteService
    {
        public Task<ExpedienteViaje?> GenerarAsync(int viajeId, CancellationToken cancellationToken = default) =>
            throw new IOException("El almacén no responde.");
        public Task<int> GenerarPendientesAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);
    }

    [Fact]
    public async Task FallaAlGenerar_LaAprobacionSeMantiene_QuedaPendienteYElReintentoLoGenera()
    {
        var (viajeId, _) = await SembrarAsync();
        await using var conFalla = _fabrica.WithWebHostBuilder(b =>
            b.ConfigureTestServices(s => s.AddScoped<IExpedienteService, ExpedienteQueFalla>()));
        var (admin, _) = await Sembrador.SesionAsync(conFalla, Roles.Administrador);
        using (admin)
        {
            var detalle = (await AprobacionPruebas.AprobarOkAsync(admin, viajeId, _fabrica)).GetProperty("viaje");
            detalle.GetProperty("estado").GetString().ShouldBe("Aprobado");
            detalle.GetProperty("expedientePendiente").GetBoolean().ShouldBeTrue();
            (await admin.GetAsync($"/api/viajes/{viajeId}/expediente.pdf")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
        (await DbAsync(db => db.Auditoria.CountAsync(a => a.Accion == AccionesAuditoria.ExpedienteFallido && a.EntidadId == viajeId.ToString())))
            .ShouldBe(1);

        // La tarea de reintentos lo genera; correrla otra vez no genera un segundo.
        (await Sembrador.EnScopeAsync(_fabrica, sp => sp.GetRequiredService<IExpedienteService>().GenerarPendientesAsync())).ShouldBeGreaterThanOrEqualTo(1);
        await Sembrador.EnScopeAsync(_fabrica, sp => sp.GetRequiredService<IExpedienteService>().GenerarPendientesAsync());
        (await DbAsync(db => db.ExpedientesViaje.CountAsync(e => e.ViajeId == viajeId))).ShouldBe(1);
        (await DbAsync(db => db.Viajes.Where(v => v.Id == viajeId).Select(v => v.ExpedientePendiente).SingleAsync())).ShouldBeFalse();
    }

    [Fact]
    public async Task ModoPlanilla_NoGeneraExpediente()
    {
        var (viajeId, _) = await SembrarAsync(ModoLiquidacion.Planilla);
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            var detalle = (await AprobacionPruebas.AprobarOkAsync(admin, viajeId)).GetProperty("viaje");
            detalle.GetProperty("expedientePendiente").GetBoolean().ShouldBeFalse();
            detalle.GetProperty("expedientes").GetInt32().ShouldBe(0);
            (await admin.GetAsync($"/api/viajes/{viajeId}/expediente.pdf")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await admin.GetAsync($"/api/viajes/{viajeId}/expediente/verificar")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
    }
}
