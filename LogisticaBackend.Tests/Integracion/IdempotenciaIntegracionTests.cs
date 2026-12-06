using System.Net;
using LogisticaBackend.Auth;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Services.Idempotencia;
using LogisticaBackend.Tests.Integracion.Infraestructura;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;

namespace LogisticaBackend.Tests.Integracion;

/// <summary>H39: el encabezado Idempotency-Key hace que un mismo envío no repita la operación.</summary>
[Collection(ColeccionIntegracion.Nombre)]
public class IdempotenciaIntegracionTests
{
    private readonly FabricaApi _fabrica;

    public IdempotenciaIntegracionTests(PostgresFixture postgres) => _fabrica = Fabricas.Principal(postgres);

    private static object Pago(decimal valor = 1_000m) =>
        new { viajeId = (int?)null, tipo = "PagoEmpresa", valor, fecha = "2026-11-10", medio = "Transferencia", nota = "Prueba H39" };

    [Fact]
    public async Task DosClicsEnElMismoInstante_UnSoloPago_YLasDosRespuestasIguales()
    {
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            var conductorId = await ConductorAsync();
            await admin.PedirTokenCsrfAsync();
            var clave = Guid.NewGuid().ToString();
            var respuestas = await Task.WhenAll(
                admin.PostAsync($"/api/conductores/{conductorId}/pagos", Pago(), claveIdempotencia: clave),
                admin.PostAsync($"/api/conductores/{conductorId}/pagos", Pago(), claveIdempotencia: clave));

            respuestas.Select(r => r.StatusCode).ShouldAllBe(s => s == HttpStatusCode.Created);
            var cuerpos = await Task.WhenAll(respuestas.Select(r => r.Content.ReadAsStringAsync()));
            (await Json(cuerpos[0])).GetProperty("id").GetInt64().ShouldBe((await Json(cuerpos[1])).GetProperty("id").GetInt64());
            respuestas.Count(r => r.Headers.Contains(FiltroIdempotencia.EncabezadoRepetido)).ShouldBe(1);
            (await PagosAsync(conductorId)).ShouldBe(1);
        }
    }

    /// <summary>
    /// Los dos envíos se cruzan con certeza: el primero ya insertó la clave y está dentro de la operación
    /// (detenido en el bloqueo del conductor, que la prueba retiene) cuando llega el segundo, que no la ve
    /// confirmada y espera en el índice único. Al soltar, el segundo recibe la respuesta del primero.
    /// </summary>
    [Fact]
    public async Task MismaClaveYMismoCuerpoAlMismoTiempo_ElSegundoRecibeLaRespuestaDelPrimero_SinErrorYUnSoloPago()
    {
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            var conductorId = await ConductorAsync();
            await admin.PedirTokenCsrfAsync();
            var clave = Guid.NewGuid().ToString();
            var ruta = $"/api/conductores/{conductorId}/pagos";

            Task<HttpResponseMessage> primero, segundo;
            await using (var retenido = await RetenerConductorAsync(conductorId))
            {
                primero = admin.PostAsync(ruta, Pago(), claveIdempotencia: clave);
                await EsperarDetenidasAsync(1, primero); // clave insertada, esperando al conductor
                segundo = admin.PostAsync(ruta, Pago(), claveIdempotencia: clave);
                await EsperarDetenidasAsync(2, primero, segundo); // esperando en el índice único de la clave
                (await DbAsync(db => db.ClavesIdempotencia.CountAsync(c => c.Clave == Guid.Parse(clave)))).ShouldBe(0); // nada confirmado aún
            }
            var (r1, r2) = (await primero, await segundo);

            r1.StatusCode.ShouldBe(HttpStatusCode.Created);
            r2.StatusCode.ShouldBe(HttpStatusCode.Created);
            r1.Headers.Contains(FiltroIdempotencia.EncabezadoRepetido).ShouldBeFalse();
            r2.Headers.GetValues(FiltroIdempotencia.EncabezadoRepetido).ShouldBe(["true"]);
            (await r2.Content.ReadAsStringAsync()).ShouldBe(await r1.Content.ReadAsStringAsync());
            (await PagosAsync(conductorId)).ShouldBe(1);
        }
    }

    [Fact]
    public async Task ReintentoDespuesDeUnCorte_DevuelveLaMismaRespuesta_SinRepetir()
    {
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            var conductorId = await ConductorAsync();
            var clave = Guid.NewGuid().ToString();
            var primera = await admin.PostAsync($"/api/conductores/{conductorId}/pagos", Pago(), claveIdempotencia: clave);
            primera.StatusCode.ShouldBe(HttpStatusCode.Created);
            // La respuesta se perdió en el camino: el navegador reintenta el mismo envío, con la misma clave.
            var reintento = await admin.PostAsync($"/api/conductores/{conductorId}/pagos", Pago(), claveIdempotencia: clave);

            reintento.StatusCode.ShouldBe(HttpStatusCode.Created);
            reintento.Headers.GetValues(FiltroIdempotencia.EncabezadoRepetido).ShouldBe(["true"]);
            (await reintento.Content.ReadAsStringAsync()).ShouldBe(await primera.Content.ReadAsStringAsync());
            (await PagosAsync(conductorId)).ShouldBe(1);
        }
    }

    [Fact]
    public async Task MismaClaveConOtroValor_422_YNoRegistraNada()
    {
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            var conductorId = await ConductorAsync();
            var clave = Guid.NewGuid().ToString();
            (await admin.PostAsync($"/api/conductores/{conductorId}/pagos", Pago(1_000m), claveIdempotencia: clave)).StatusCode.ShouldBe(HttpStatusCode.Created);
            var otra = await admin.PostAsync($"/api/conductores/{conductorId}/pagos", Pago(2_000m), claveIdempotencia: clave);

            otra.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await otra.JsonAsync()).GetProperty("detail").GetString().ShouldBe(FiltroIdempotencia.MensajeOtroCuerpo);
            // La misma clave en otra ruta, también.
            (await admin.PostAsync($"/api/conductores/{conductorId}/ajustes", new { valor = 1_000m, justificacion = "x" }, claveIdempotencia: clave))
                .StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await PagosAsync(conductorId)).ShouldBe(1);
        }
    }

    [Fact]
    public async Task LaClaveDeUnUsuarioNoLeSirveAOtro()
    {
        var (a, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        var (b, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (a)
        using (b)
        {
            var conductorId = await ConductorAsync();
            var clave = Guid.NewGuid().ToString();
            var deA = await a.PostAsync($"/api/conductores/{conductorId}/pagos", Pago(), claveIdempotencia: clave);
            var deB = await b.PostAsync($"/api/conductores/{conductorId}/pagos", Pago(), claveIdempotencia: clave);

            deA.StatusCode.ShouldBe(HttpStatusCode.Created);
            deB.StatusCode.ShouldBe(HttpStatusCode.Created);
            deB.Headers.Contains(FiltroIdempotencia.EncabezadoRepetido).ShouldBeFalse();
            (await deB.JsonAsync()).GetProperty("id").GetInt64().ShouldNotBe((await deA.JsonAsync()).GetProperty("id").GetInt64());
            (await PagosAsync(conductorId)).ShouldBe(2);
        }
    }

    [Theory]
    [InlineData("pagos")]
    [InlineData("ajustes")]
    [InlineData("saldo-inicial")]
    [InlineData("traslados")]
    [InlineData("justificaciones")]
    public async Task SinEncabezado_400_YNoRegistraNada(string ruta)
    {
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            var (conductorId, viajeId) = await ViajeAsync();
            var (url, cuerpo) = ruta switch
            {
                "pagos" => ($"/api/conductores/{conductorId}/pagos", Pago()),
                "ajustes" => ($"/api/conductores/{conductorId}/ajustes", new { valor = 1_000m, justificacion = "x" }),
                "saldo-inicial" => ($"/api/conductores/{conductorId}/saldo-inicial", (object)new { valor = 1_000m, fechaCorte = "2026-11-01", justificacion = "x" }),
                "traslados" => ($"/api/viajes/{viajeId}/traslados", new { fecha = "2026-11-02", valor = 1_000m, medio = "Transferencia" }),
                _ => ($"/api/viajes/{viajeId}/justificaciones", new { categoria = "PARQUEO", valor = 1_000m, texto = "x" }),
            };
            var sinClave = await admin.PostAsync(url, cuerpo, claveIdempotencia: null);
            sinClave.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await sinClave.JsonAsync()).GetProperty("detail").GetString().ShouldBe(FiltroIdempotencia.MensajeSinClave);
            (await admin.PostAsync(url, cuerpo, claveIdempotencia: "no-es-un-uuid")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

            await DbAsync(async db =>
            {
                (await db.MovimientosSaldo.CountAsync(m => m.ConductorId == conductorId)).ShouldBe(0);
                (await db.Traslados.CountAsync(t => t.ViajeId == viajeId)).ShouldBe(1); // el sembrado
                (await db.JustificacionesSinSoporte.CountAsync(j => j.ViajeId == viajeId)).ShouldBe(0);
                return true;
            });
            // Con la clave, la misma petición entra.
            ((int)(await admin.PostAsync(url, cuerpo)).StatusCode).ShouldBeLessThan(300);
        }
    }

    [Fact]
    public async Task TrasladoYJustificacion_DosEnviosALaVezConLaMismaClave_UnoSolo()
    {
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            var (_, viajeId) = await ViajeAsync();
            await admin.PedirTokenCsrfAsync();
            var traslado = new { fecha = "2026-11-02", valor = 50_000m, medio = "Transferencia" };
            var clave = Guid.NewGuid().ToString();
            var r1 = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => admin.PostAsync($"/api/viajes/{viajeId}/traslados", traslado, claveIdempotencia: clave)));
            var justificacion = new { categoria = "PARQUEO", valor = 1_000m, texto = "Doble envío" };
            var otra = Guid.NewGuid().ToString();
            var r2 = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => admin.PostAsync($"/api/viajes/{viajeId}/justificaciones", justificacion, claveIdempotencia: otra)));

            r1.Concat(r2).Select(r => r.StatusCode).ShouldAllBe(s => s == HttpStatusCode.Created);
            await DbAsync(async db =>
            {
                (await db.Traslados.CountAsync(t => t.ViajeId == viajeId)).ShouldBe(2); // el sembrado y uno solo nuevo
                (await db.JustificacionesSinSoporte.CountAsync(j => j.ViajeId == viajeId)).ShouldBe(1);
                return true;
            });
        }
    }

    [Fact]
    public async Task UnEnvioQueFalla_NoGuardaLaClave_YElReintentoCorregidoEntra()
    {
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            var conductorId = await ConductorAsync();
            var clave = Guid.NewGuid().ToString();
            // Un viaje que no es del conductor: 422 y nada guardado, ni siquiera la clave.
            var mal = await admin.PostAsync($"/api/conductores/{conductorId}/pagos",
                new { viajeId = int.MaxValue, tipo = "PagoEmpresa", valor = 1_000m, fecha = "2026-11-10" }, claveIdempotencia: clave);
            mal.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await DbAsync(db => db.ClavesIdempotencia.CountAsync(c => c.Clave == Guid.Parse(clave)))).ShouldBe(0);

            (await admin.PostAsync($"/api/conductores/{conductorId}/pagos", Pago(), claveIdempotencia: clave)).StatusCode.ShouldBe(HttpStatusCode.Created);
            (await PagosAsync(conductorId)).ShouldBe(1);
        }
    }

    [Fact]
    public async Task LasClavesSeBorranALosSieteDias_YUnaVencidaNoCuenta()
    {
        var (admin, usuario) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            var conductorId = await ConductorAsync();
            var clave = Guid.NewGuid();
            (await admin.PostAsync($"/api/conductores/{conductorId}/pagos", Pago(), claveIdempotencia: clave.ToString())).StatusCode.ShouldBe(HttpStatusCode.Created);
            var reciente = Guid.NewGuid();
            await DbAsync(async db =>
            {
                // Se envejece la primera; otra de hace 6 días sigue vigente.
                await db.ClavesIdempotencia.Where(c => c.Clave == clave).ExecuteUpdateAsync(u => u.SetProperty(c => c.CreadaEn, DateTime.UtcNow.AddDays(-8)));
                db.ClavesIdempotencia.Add(new ClaveIdempotencia
                {
                    UsuarioId = usuario.Id, Clave = reciente, Ruta = "POST /x", HashCuerpo = new string('0', 64), Estado = 201, Respuesta = "{}",
                    CreadaEn = DateTime.UtcNow.AddDays(-6),
                });
                await db.SaveChangesAsync();
                return true;
            });

            // Vencida: la misma clave vuelve a registrar el pago.
            var otraVez = await admin.PostAsync($"/api/conductores/{conductorId}/pagos", Pago(), claveIdempotencia: clave.ToString());
            otraVez.StatusCode.ShouldBe(HttpStatusCode.Created);
            otraVez.Headers.Contains(FiltroIdempotencia.EncabezadoRepetido).ShouldBeFalse();
            (await PagosAsync(conductorId)).ShouldBe(2);

            await DbAsync(db => db.ClavesIdempotencia.Where(c => c.Clave == clave).ExecuteUpdateAsync(u => u.SetProperty(c => c.CreadaEn, DateTime.UtcNow.AddDays(-8))));
            await Sembrador.EnScopeAsync(_fabrica, sp => sp.GetRequiredService<LimpiezaClavesIdempotencia>().EjecutarAsync());
            (await DbAsync(db => db.ClavesIdempotencia.CountAsync(c => c.Clave == clave))).ShouldBe(0);
            (await DbAsync(db => db.ClavesIdempotencia.CountAsync(c => c.Clave == reciente))).ShouldBe(1);
        }
    }

    // ------------------------------------------------------------------ auxiliares

    /// <summary>Retiene la fila del conductor (FOR UPDATE) desde otra conexión hasta que se libere.</summary>
    private async Task<IAsyncDisposable> RetenerConductorAsync(int conductorId)
    {
        var conexion = new NpgsqlConnection(_fabrica.CadenaConexion);
        await conexion.OpenAsync();
        var transaccion = await conexion.BeginTransactionAsync();
        await using var cmd = new NpgsqlCommand($"SELECT 1 FROM conductores WHERE id = {conductorId} FOR UPDATE", conexion, transaccion);
        await cmd.ExecuteNonQueryAsync();
        return new Liberar(async () =>
        {
            await transaccion.CommitAsync();
            await conexion.DisposeAsync();
        });
    }

    private sealed class Liberar(Func<Task> accion) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await accion();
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
                await terminada;
                throw new InvalidOperationException("Un envío terminó sin quedar detenido en un bloqueo.");
            }
            if (DateTime.UtcNow > limite) throw new TimeoutException($"No hay {cuantas} envíos detenidos en un bloqueo.");
            await Task.Delay(20);
        }
    }

    private static Task<System.Text.Json.JsonElement> Json(string cuerpo) =>
        Task.FromResult(System.Text.Json.JsonDocument.Parse(cuerpo).RootElement.Clone());

    private Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> consulta) =>
        Sembrador.EnScopeAsync(_fabrica, sp => consulta(sp.GetRequiredService<AppDbContext>()));

    private Task<int> PagosAsync(int conductorId) =>
        DbAsync(db => db.MovimientosSaldo.CountAsync(m => m.ConductorId == conductorId && m.Tipo == TipoMovimientoSaldo.PagoEmpresa));

    private Task<int> ConductorAsync() => DbAsync(async db =>
    {
        var c = new Conductor
        {
            Codigo = $"I{Random.Shared.Next(1_000_000, 9_999_999)}", NombreCompleto = "CONDUCTOR IDEMPOTENCIA",
            Cedula = Random.Shared.Next(100_000_000, 999_999_999).ToString(),
        };
        db.Conductores.Add(c);
        await db.SaveChangesAsync();
        return c.Id;
    });

    /// <summary>Viaje en revisión, modo Soportes, con planilla (PARQUEO sin soporte, para justificar) y un traslado.</summary>
    private async Task<(int ConductorId, int ViajeId)> ViajeAsync()
    {
        var conductorId = await ConductorAsync();
        var placa = $"{string.Concat(Enumerable.Range(0, 3).Select(_ => (char)('A' + Random.Shared.Next(26))))}{Random.Shared.Next(0, 1000):000}";
        var viajeId = await DbAsync(async db =>
        {
            var viaje = new Viaje
            {
                ConductorId = conductorId, Vehiculo = new Vehiculo { Placa = placa, Tipo = "Tractomula" },
                Origen = "BOGOTA", Destino = "MEDELLIN", Cliente = "CLIENTE H39", Flete = 3_000_000m,
                FechaInicio = new DateOnly(2026, 11, 1), ModoLiquidacion = ModoLiquidacion.Soportes, Estado = EstadoViaje.EnRevision,
            };
            viaje.Traslados.Add(new Traslado { Fecha = new DateOnly(2026, 11, 1), Valor = 1_000m, Medio = MedioTraslado.Transferencia });
            db.Viajes.Add(viaje);
            await db.SaveChangesAsync();
            var planilla = new PlanillaViaje
            {
                ViajeId = viaje.Id, Placa = placa, Conductor = "CONDUCTOR IDEMPOTENCIA", Origen = "BOGOTA", Destino = "MEDELLIN",
                FechaInicial = new DateOnly(2026, 11, 1), FechaFinal = new DateOnly(2026, 11, 5),
                Flete = 3_000_000m, Anticipo = 1_000m, TotalGastos = 50_000m, TotalGastosDeclarado = 50_000m, EstadoRevision = EstadoRevision.Aprobado,
            };
            planilla.Gastos.Add(new GastoDetalle { Concepto = "PARQUEO", ConceptoCanonico = "PARQUEO", Valor = 50_000m, Orden = 1 });
            db.Planillas.Add(planilla);
            await db.SaveChangesAsync();
            return viaje.Id;
        });
        return (conductorId, viajeId);
    }
}
