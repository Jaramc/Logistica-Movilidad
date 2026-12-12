using System.Net;
using System.Text.RegularExpressions;
using LogisticaBackend.Auth;
using LogisticaBackend.Configuration;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Services;
using LogisticaBackend.Services.LecturaSoportes;
using LogisticaBackend.SharePoint;
using LogisticaBackend.SharePoint.Sincronizacion;
using LogisticaBackend.Tests.Integracion.Infraestructura;
using LogisticaBackend.Tests.LecturaSoportes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using SkiaSharp;

namespace LogisticaBackend.Tests.Integracion;

using Soporte = LogisticaBackend.Domain.Entities.Soporte;

/// <summary>
/// Bloque 6 de la fase 3: punta a punta con el falso de SharePoint y el de Azure. Un viaje de la app
/// en modo Soportes con soportes que disparan A04, A05, A07, A08 y A12; una planilla que dispara A01
/// roja y A03; el Revisor no puede aprobar ni aceptar una roja; el Administrador decide, justifica y
/// aprueba en rojo (cierre con el saldo calculado y expediente que verifica); un soporte tardío (A15);
/// A13 a los 31 días y un pago que la resuelve; y nada de alertas ni semáforo llega a SharePoint.
/// Datos ficticios: el repositorio es público.
/// </summary>
[Collection(ColeccionIntegracion.Nombre)]
public partial class Fase3E2ETests
{
    private const string PlacaSembrada = "FKP364";
    private const string NitEmpresa = "900123456"; // Empresa:Nit de las pruebas

    private readonly FabricaApi _fabrica;
    private readonly SitioViajesFalso _sitio;

    public Fase3E2ETests(PostgresFixture postgres)
    {
        _fabrica = Fabricas.SharePoint(postgres);
        _sitio = _fabrica.Services.GetRequiredService<SitioViajesFalso>();
        _fabrica.AzureSoportes.Disponible = true;
        _fabrica.AzureSoportes.FallarSiempre = null;
        _fabrica.AzureSoportes.PorDefecto = null;
        _sitio.FallarProximas(0);
    }

    [GeneratedRegex(@"\bA\d{2}\b")]
    private static partial Regex CodigoAlerta();

    private Task<ResultadoSincronizacion> CicloAsync() =>
        Sembrador.EnScopeAsync(_fabrica, sp => sp.GetRequiredService<SincronizadorSharePoint>().EjecutarCicloAsync());

    private Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> consulta) =>
        Sembrador.EnScopeAsync(_fabrica, sp => consulta(sp.GetRequiredService<AppDbContext>()));

    private async Task<(int Id, Guid Oid, string Cedula)> ConductorVinculadoAsync(string nombre, string cuenta)
    {
        var oid = Guid.NewGuid();
        var cedula = Random.Shared.Next(100_000_000, 999_999_999).ToString();
        var id = await DbAsync(async db =>
        {
            var c = new Conductor
            {
                Codigo = $"F{Random.Shared.Next(1_000_000, 9_999_999)}", NombreCompleto = nombre, Cedula = cedula,
                EntraObjectId = oid, CuentaMicrosoft = cuenta,
            };
            db.Conductores.Add(c);
            await db.SaveChangesAsync();
            return c.Id;
        });
        return (id, oid, cedula);
    }

    private int SoporteComo(Guid oid, int viajeItem, string tipo, decimal valor, string categoria, string nombreFoto, byte[] foto,
        string? nombreVendedor = null, string? documentoVendedor = null)
    {
        var item = _sitio.CrearComo(oid, ListaSitio.Soportes, new Dictionary<string, object?>
        {
            [CamposSp.ViajeLookupId] = viajeItem, [CamposSp.Tipo] = tipo, [CamposSp.ValorConductor] = valor, [CamposSp.Categoria] = categoria,
            [CamposSp.NombreVendedor] = nombreVendedor, [CamposSp.DocumentoVendedor] = documentoVendedor,
            [CamposSp.CapturadoEn] = "2026-11-02T13:45:10Z", [CamposSp.Listo] = true,
        });
        _sitio.Adjuntar(ListaSitio.Soportes, item, nombreFoto, foto);
        return item;
    }

    private Task<Soporte> SoporteAsync(int spItemId) => DbAsync(db => db.Soportes.AsNoTracking().SingleAsync(s => s.SpItemId == spItemId));

    private Task<List<AlertaViaje>> AlertasAsync(int viajeId) =>
        DbAsync(db => db.AlertasViaje.AsNoTracking().Where(a => a.ViajeId == viajeId).OrderBy(a => a.Id).ToListAsync());

    private static async Task<uint> VersionAsync(ClienteApi cliente, int viajeId, int soporteId)
    {
        var lista = await (await cliente.GetAsync($"/api/viajes/{viajeId}/soportes")).JsonAsync();
        return lista.GetProperty("soportes").EnumerateArray()
            .Single(s => s.GetProperty("id").GetInt32() == soporteId).GetProperty("version").GetUInt32();
    }

    /// <summary>La misma foto, reducida al 60 % y recomprimida en JPEG de baja calidad (A05).</summary>
    private static byte[] Recomprimida(byte[] jpeg)
    {
        using var original = SKBitmap.Decode(jpeg);
        using var reducida = original.Resize(new SKImageInfo(original.Width * 6 / 10, original.Height * 6 / 10),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        using var imagen = SKImage.FromBitmap(reducida);
        using var datos = imagen.Encode(SKEncodedImageFormat.Jpeg, 45);
        return datos.ToArray();
    }

    /// <summary>La tarea diaria y la cuenta con un reloj fijo (los movimientos son de solo inserción: no se envejecen).</summary>
    private Task<T> ConRelojAsync<T>(TimeSpan adelante, Func<TareaAlertasDiaria, ICuentaConductorService, Task<T>> accion) =>
        Sembrador.EnScopeAsync(_fabrica, async sp =>
        {
            var reloj = new LogisticaBackend.Tests.Soporte.RelojFijo(DateTimeOffset.UtcNow + adelante);
            var db = sp.GetRequiredService<AppDbContext>();
            var reevaluador = new ReevaluadorAlertas(db, sp.GetRequiredService<BloqueoViaje>(), sp.GetRequiredService<IConciliacionService>(), sp.GetRequiredService<IAuditoriaService>(),
                sp.GetRequiredService<IOptions<AlertasOptions>>(), sp.GetRequiredService<IOptions<EmpresaOptions>>(), reloj);
            var tarea = new TareaAlertasDiaria(db, sp.GetRequiredService<BloqueoViaje>(), reevaluador, NullLogger<TareaAlertasDiaria>.Instance);
            var cuenta = new CuentaConductorService(db, reloj, sp.GetRequiredService<IAuditoriaService>(), sp.GetRequiredService<IConciliacionService>(), reevaluador, sp.GetRequiredService<BloqueoViaje>());
            return await accion(tarea, cuenta);
        });

    [Fact]
    public async Task FlujoCompleto_AlertasSemaforoAprobacionEnRojoExpedienteA15YA13_SinPublicarAlertas()
    {
        await CicloAsync();
        var escriturasAntes = _sitio.Escrituras.Count;

        // Otro conductor (C02) ya tiene, en su propio viaje, la factura con el CUFE que C01 va a repetir (A04).
        var cufeDuplicado = ImagenesQr.Cufe("e2e3-dup-1");
        var (soporteDeC02, viajeDeC02) = await DbAsync(async db =>
        {
            var c02 = new Conductor { Codigo = $"F{Random.Shared.Next(1_000_000, 9_999_999)}", NombreCompleto = "CONDUCTOR C02", Cedula = Random.Shared.Next(100_000_000, 999_999_999).ToString() };
            var vehiculo = new Vehiculo { Placa = "FEE" + Random.Shared.Next(100, 999), Tipo = "Tractomula" };
            var viaje = new Viaje { Conductor = c02, Vehiculo = vehiculo, Origen = "CALI", Destino = "PASTO", Cliente = "CLIENTE DOS", FechaInicio = new DateOnly(2026, 10, 1), Estado = EstadoViaje.Aprobado };
            var s = new Soporte
            {
                Viaje = viaje, SpItemId = Random.Shared.Next(8_000_000, 9_000_000), Tipo = TipoSoporte.FacturaElectronica, ValorConductor = 50_000m,
                CategoriaConductor = "PEAJES", Estado = EstadoSoporte.Aceptado, ValorLeido = 50_000m, ValorAceptado = 50_000m, Cufe = cufeDuplicado,
            };
            db.Soportes.Add(s);
            await db.SaveChangesAsync();
            return (s.Id, viaje.Id);
        });

        // C01 abre su viaje desde la app: flete 3.000.000 (porcentaje 300.000).
        var c01 = await ConductorVinculadoAsync("CONDUCTOR C01", "conductor1@ejemplo.com");
        var placaItem = (await _sitio.ListarPlacasAsync())[PlacaSembrada];
        var perfilC01 = _sitio.CrearComo(c01.Oid, ListaSitio.Perfiles, new Dictionary<string, object?>());
        var viajeItem = _sitio.CrearComo(c01.Oid, ListaSitio.Viajes, new Dictionary<string, object?>
        {
            [CamposSp.PlacaLookupId] = placaItem, [CamposSp.Origen] = "BUENAVENTURA", [CamposSp.Destino] = "MEDELLIN",
            [CamposSp.Cliente] = "CLIENTE EJEMPLO", [CamposSp.Manifiesto] = "MAN-E2E3-01", [CamposSp.Flete] = 3_000_000,
            [CamposSp.AnticipoDeclarado] = 1_000_000, [CamposSp.FechaInicio] = "2026-11-01T05:00:00Z", [CamposSp.EstadoApp] = CamposSp.EstadoAppAbierto,
        });
        await CicloAsync();
        var viajeId = await DbAsync(db => db.Viajes.Where(v => v.SpItemId == viajeItem).Select(v => v.Id).SingleAsync());
        (await DbAsync(db => db.Viajes.Where(v => v.Id == viajeId).Select(v => v.ModoLiquidacion).SingleAsync())).ShouldBe(ModoLiquidacion.Soportes);

        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        var (revisor, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (admin)
        using (revisor)
        {
            (await admin.PostAsync($"/api/viajes/{viajeId}/traslados", new { fecha = "2026-11-01", valor = 1_000_000m, medio = "Transferencia" }))
                .StatusCode.ShouldBe(HttpStatusCode.Created);

            // 1. Los soportes.
            // A08: el QR dice 200.000 y lo impreso (Azure) 260.000. A nombre de la empresa: sin A07.
            var fotoA08 = ImagenesQr.FotoConQr(ImagenesQr.TextoConClaves(total: 200_000m, cufe: ImagenesQr.Cufe("e2e3-a08-2"), comprador: NitEmpresa));
            _fabrica.AzureSoportes.Programar(fotoA08, new LecturaAzure(260_000m, "900.123.456-8", "ESTACION", new DateOnly(2026, 11, 2), 0.9m));
            var itemA08 = SoporteComo(c01.Oid, viajeItem, "FacturaElectronica", 200_000m, "ACPM", "factura-a08.jpg", fotoA08);

            // A04: el mismo CUFE que la factura de C02. Lo impreso coincide con el QR.
            var fotoA04 = ImagenesQr.FotoConQr(ImagenesQr.TextoConClaves(total: 50_000m, cufe: cufeDuplicado, comprador: NitEmpresa), margen: 150);
            _fabrica.AzureSoportes.Programar(fotoA04, new LecturaAzure(50_000m, "900.123.456-8", "PEAJES SAS", new DateOnly(2026, 11, 2), 0.9m));
            var itemA04 = SoporteComo(c01.Oid, viajeItem, "FacturaElectronica", 50_000m, "PEAJES", "factura-a04.jpg", fotoA04);

            // A05: un tiquete y, después, la misma foto recomprimida y reducida en otro soporte.
            var fotoTiquete = ImagenesQr.FotoSinQr();
            var fotoRecomprimida = Recomprimida(fotoTiquete);
            _fabrica.AzureSoportes.Programar(fotoTiquete, new LecturaAzure(18_700m, "800197268-4", "PEAJE DE PRUEBA", new DateOnly(2026, 11, 2), 0.95m));
            // La misma foto se lee igual (H15: A05 es roja solo si coinciden el valor y la fecha).
            _fabrica.AzureSoportes.Programar(fotoRecomprimida, new LecturaAzure(18_700m, "800197268-4", "PEAJE DE PRUEBA", new DateOnly(2026, 11, 2), 0.95m));
            var itemTiquete = SoporteComo(c01.Oid, viajeItem, "TiquetePeaje", 18_700m, "PEAJES", "tiquete.jpg", fotoTiquete);
            await CicloAsync(); // el original entra antes que la copia
            var itemA05 = SoporteComo(c01.Oid, viajeItem, "TiquetePeaje", 18_700m, "PEAJES", "tiquete-2.jpg", fotoRecomprimida);

            // A07: factura a nombre de un tercero (ni la empresa ni C01).
            var fotoA07 = ImagenesQr.FotoConQr(ImagenesQr.TextoConClaves(total: 100_000m, cufe: ImagenesQr.Cufe("e2e3-a07-3"), comprador: "800111222"), margen: 220);
            _fabrica.AzureSoportes.Programar(fotoA07, new LecturaAzure(100_000m, "900.123.456-8", "ESTACION", new DateOnly(2026, 11, 2), 0.9m));
            var itemA07 = SoporteComo(c01.Oid, viajeItem, "FacturaElectronica", 100_000m, "ACPM", "factura-a07.jpg", fotoA07);

            // A12: recibo informal con nombre pero sin documento de quien cobra.
            var itemA12 = SoporteComo(c01.Oid, viajeItem, "ReciboInformal", 30_000m, "OTROS", "recibo.jpg", ImagenesQr.FotoSinQr(foto: "2"), nombreVendedor: "TIENDA DE LA VIA");
            await CicloAsync();

            var sA08 = await SoporteAsync(itemA08);
            var sA04 = await SoporteAsync(itemA04);
            var sTiquete = await SoporteAsync(itemTiquete);
            var sA05 = await SoporteAsync(itemA05);
            var sA07 = await SoporteAsync(itemA07);
            var sA12 = await SoporteAsync(itemA12);
            var alertas = await AlertasAsync(viajeId);
            alertas.ShouldContain(a => a.Codigo == "A08" && a.SoporteId == sA08.Id && a.Nivel == NivelAlerta.Roja);
            alertas.ShouldContain(a => a.Codigo == "A04" && a.SoporteId == sA04.Id && a.Nivel == NivelAlerta.Roja && a.Detalle.Contains($"soporte #{soporteDeC02} (viaje #{viajeDeC02})"));
            alertas.ShouldContain(a => a.Codigo == "A05" && a.SoporteId == sA05.Id && a.Detalle.Contains($"soporte #{sTiquete.Id}"));
            alertas.ShouldContain(a => a.Codigo == "A07" && a.SoporteId == sA07.Id && a.Nivel == NivelAlerta.Amarilla);
            alertas.ShouldContain(a => a.Codigo == "A12" && a.SoporteId == sA12.Id);
            alertas.ShouldNotContain(a => a.Codigo == "A07" && (a.SoporteId == sA08.Id || a.SoporteId == sA04.Id)); // a nombre de la empresa
            // El original no se marca. Si falla, el detalle de la alerta dice con qué soporte coincidió.
            alertas.Where(a => a.Codigo == "A05" && a.SoporteId == sTiquete.Id).Select(a => a.Detalle)
                .ShouldBeEmpty($"A05 sobre el tiquete original #{sTiquete.Id} (su copia es el soporte #{sA05.Id})");

            // La administración acepta los soportes (el recibo sin lectura, con su valor y justificación).
            foreach (var s in new[] { sA08, sA04, sTiquete, sA05, sA07 })
            {
                (await admin.PostAsync($"/api/soportes/{s.Id}/aceptar", new { version = await VersionAsync(admin, viajeId, s.Id) })).StatusCode.ShouldBe(HttpStatusCode.OK);
            }
            (await admin.PostAsync($"/api/soportes/{sA12.Id}/aceptar",
                new { valorAceptado = 30_000m, justificacion = "Recibo sin lectura; valor del conductor.", version = await VersionAsync(admin, viajeId, sA12.Id) }))
                .StatusCode.ShouldBe(HttpStatusCode.OK);

            // 2. C01 envía el viaje a revisión; la administración guarda la planilla: ACPM declara 380.000
            //    contra 300.000 soportados (A01 roja: 80.000 > 50.000) y un saldo nuevo distinto (A03).
            _sitio.Adjuntar(ListaSitio.Viajes, viajeItem, "planilla.jpg", ImagenesQr.FotoSinQr(foto: "3"));
            _sitio.EditarComo(ListaSitio.Viajes, viajeItem, new Dictionary<string, object?>
            {
                [CamposSp.EstadoApp] = CamposSp.EstadoAppEnviadoARevision, [CamposSp.FechaFin] = "2026-11-04T05:00:00Z",
            });
            await CicloAsync();
            var rPlanilla = await admin.PostAsync("/api/planillas", new
            {
                viajeId, origen = "BUENAVENTURA", destino = "MEDELLIN", fechaInicial = "2026-11-01", fechaFinal = "2026-11-04",
                manifiesto = "MAN-E2E3-01", flete = 3_000_000m, anticipo = 1_000_000m,
                totalGastosDeclarado = 797_400m, saldoNuevoDeclarado = 0m,
                gastos = new[]
                {
                    new { concepto = "Porcentaje", valor = 300_000m, categoria = "PORCENTAJE" },
                    new { concepto = "ACPM", valor = 380_000m, categoria = "ACPM" },
                    new { concepto = "Peajes", valor = 87_400m, categoria = "PEAJES" },
                    new { concepto = "Otros", valor = 30_000m, categoria = "OTROS" },
                },
            });
            rPlanilla.StatusCode.ShouldBe(HttpStatusCode.Created, await rPlanilla.Content.ReadAsStringAsync());

            alertas = await AlertasAsync(viajeId);
            var a01 = alertas.Single(a => a.Clave == "A01:ACPM");
            a01.Nivel.ShouldBe(NivelAlerta.Roja);
            a01.Detalle.ShouldContain("Faltan $80.000");
            alertas.Single(a => a.Codigo == "A03").Nivel.ShouldBe(NivelAlerta.Roja);
            (await DbAsync(db => db.Viajes.Where(v => v.Id == viajeId).Select(v => v.Semaforo).SingleAsync())).ShouldBe(Semaforo.Rojo);

            // 3. El Revisor intenta aprobar (422: alertas abiertas) y aceptar una roja (403).
            var rRevisor = await revisor.PostAsync($"/api/viajes/{viajeId}/aprobar");
            rRevisor.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await rRevisor.JsonAsync()).GetProperty("alertasAbiertas").GetArrayLength().ShouldBeGreaterThanOrEqualTo(6);
            (await revisor.PostAsync($"/api/viajes/{viajeId}/alertas/{a01.Id}/decidir", new { decision = "Aceptar", comentario = "Lo doy por bueno.", version = a01.Version }))
                .StatusCode.ShouldBe(HttpStatusCode.Forbidden);

            // 4. El Administrador justifica 30.000 sin soporte en ACPM, decide todas y aprueba en rojo con justificación.
            (await admin.PostAsync($"/api/viajes/{viajeId}/justificaciones",
                new { categoria = "ACPM", valor = 30_000m, texto = "Tanqueo pagado en efectivo sin factura; confirmado con la estación." }))
                .StatusCode.ShouldBe(HttpStatusCode.Created);
            (await AlertasAsync(viajeId)).Single(a => a.Clave == "A01:ACPM").Detalle.ShouldContain("Faltan $50.000");
            await AprobacionPruebas.DecidirTodasAsync(admin, viajeId);
            (await AlertasAsync(viajeId)).ShouldNotContain(a => a.Estado == EstadoAlerta.Abierta);

            var conciliacion = await (await admin.GetAsync($"/api/viajes/{viajeId}/conciliacion")).JsonAsync();
            var saldoCalculado = conciliacion.GetProperty("saldoViajeCalculado").GetDecimal();
            // Soportes 417.400 + porcentaje 300.000 + justificado 30.000 − traslados 1.000.000.
            saldoCalculado.ShouldBe(-252_600m);

            (await revisor.PostAsync($"/api/viajes/{viajeId}/aprobar")).StatusCode.ShouldBe(HttpStatusCode.Forbidden); // en rojo
            var rAprobar = await admin.PostAsync($"/api/viajes/{viajeId}/aprobar",
                new { justificacion = "Diferencias revisadas con el conductor; se descuentan de nómina." });
            rAprobar.StatusCode.ShouldBe(HttpStatusCode.OK, await rAprobar.Content.ReadAsStringAsync());
            var aprobado = (await rAprobar.JsonAsync()).GetProperty("viaje");
            aprobado.GetProperty("saldoViaje").GetDecimal().ShouldBe(saldoCalculado);
            aprobado.GetProperty("semaforo").GetString().ShouldBe("Rojo");
            aprobado.GetProperty("expedientes").GetInt32().ShouldBe(1);
            (await DbAsync(db => db.MovimientosSaldo.SingleAsync(m => m.ViajeId == viajeId && m.Tipo == TipoMovimientoSaldo.CierreViaje)))
                .Valor.ShouldBe(saldoCalculado);

            var verificacion = await (await admin.GetAsync($"/api/viajes/{viajeId}/expediente/verificar")).JsonAsync();
            verificacion.GetProperty("coincide").GetBoolean().ShouldBeTrue();
            verificacion.GetProperty("pdfCoincide").GetBoolean().ShouldBeTrue();
            var json = await (await admin.GetAsync($"/api/viajes/{viajeId}/expediente.json")).Content.ReadAsStringAsync();
            json.ShouldContain("Diferencias revisadas con el conductor");
            json.ShouldContain("\"codigo\":\"A08\"");
            (await admin.GetAsync($"/api/viajes/{viajeId}/expediente.pdf")).Content.Headers.ContentType!.MediaType.ShouldBe("application/pdf");
            await CicloAsync();

            // 5. Un soporte nuevo después de aprobado: se rechaza en la ingesta y deja la alerta A15.
            var tardio = SoporteComo(c01.Oid, viajeItem, "TiquetePeaje", 9_000m, "PEAJES", "tardio.jpg", ImagenesQr.FotoSinQr(foto: "4"));
            await CicloAsync();
            (await DbAsync(db => db.Soportes.AnyAsync(s => s.SpItemId == tardio))).ShouldBeFalse();
            _sitio.Campos(ListaSitio.Soportes, tardio)[CamposSp.MotivoRechazo].ShouldBe("El viaje ya fue aprobado y no recibe más soportes.");
            var a15 = (await AlertasAsync(viajeId)).Single(a => a.Codigo == "A15");
            a15.Clave.ShouldBe($"A15:sp:{tardio}");
            a15.Estado.ShouldBe(EstadoAlerta.Abierta);

            // 6. 31 días sin pago: la tarea diaria deja A13; un descuento de nómina que salda la partida la resuelve.
            await ConRelojAsync(TimeSpan.FromDays(30), (tarea, _) => tarea.EjecutarAsync());
            (await AlertasAsync(viajeId)).ShouldNotContain(a => a.Codigo == "A13");
            await ConRelojAsync(TimeSpan.FromDays(31), (tarea, _) => tarea.EjecutarAsync());
            var a13 = (await AlertasAsync(viajeId)).Single(a => a.Codigo == "A13");
            a13.Estado.ShouldBe(EstadoAlerta.Abierta);
            a13.Detalle.ShouldContain("$252.600 a favor de la empresa");

            await ConRelojAsync(TimeSpan.FromDays(32), (_, cuenta) => cuenta.RegistrarPagoAsync(c01.Id, viajeId, TipoPago.DescuentoNomina, 252_600m,
                DateOnly.FromDateTime(DateTime.UtcNow), "2026-12-1", null, "Descuento de la quincena", null));
            (await AlertasAsync(viajeId)).Single(a => a.Codigo == "A13").Estado.ShouldBe(EstadoAlerta.Resuelta);
            (await DbAsync(db => db.Viajes.Where(v => v.Id == viajeId).Select(v => v.Estado).SingleAsync())).ShouldBe(EstadoViaje.Saldado);
            await CicloAsync();
        }

        // 7. Nada de las alertas ni del semáforo se publicó en SharePoint: ni el campo Semaforo, ni códigos, ni textos.
        _sitio.Campos(ListaSitio.Viajes, viajeItem).GetValueOrDefault(CamposSp.Semaforo).ShouldBeNull();
        var detalles = (await AlertasAsync(viajeId)).Select(a => a.Detalle).ToList();
        var escrituras = _sitio.Escrituras.Skip(escriturasAntes).Where(x => x.Lista != ListaSitio.Placas).ToList();
        escrituras.ShouldNotBeEmpty();
        foreach (var escritura in escrituras)
        {
            escritura.Campos.Keys.ShouldNotContain(CamposSp.Semaforo);
            foreach (var valor in escritura.Campos.Values.OfType<string>())
            {
                CodigoAlerta().IsMatch(valor).ShouldBeFalse($"Se publicó un código de alerta: {valor}");
                valor.ShouldNotContain("alerta", Case.Insensitive);
                valor.ShouldNotContain("semáforo", Case.Insensitive);
                valor.ShouldNotContain("Rojo");
                foreach (var detalle in detalles) valor.ShouldNotContain(detalle);
            }
        }
        // Lo que el conductor sí ve: el estado de sus soportes y su saldo.
        _sitio.Campos(ListaSitio.Viajes, viajeItem)[CamposSp.EstadoSistema].ShouldBe("Saldado");
        _sitio.Campos(ListaSitio.Perfiles, perfilC01)[CamposSp.SaldoActual].ShouldBe(0m);
    }
}
