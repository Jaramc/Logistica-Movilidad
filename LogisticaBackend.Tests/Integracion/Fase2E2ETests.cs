using System.Net;
using LogisticaBackend.Auth;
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
using Shouldly;

namespace LogisticaBackend.Tests.Integracion;

using Soporte = LogisticaBackend.Domain.Entities.Soporte;

/// <summary>
/// Bloque 9 de la fase 2: punta a punta con el falso de SharePoint y el falso de Azure. C01 abre un
/// viaje en JYP108 desde la app, sube tres soportes, edita uno, C02 intenta colarse en su viaje, la
/// administración revisa y aprueba, y se verifica lo publicado en los elementos de los dos.
/// Datos ficticios: el repositorio es público.
/// </summary>
[Collection(ColeccionIntegracion.Nombre)]
public class Fase2E2ETests
{
    private const string PlacaSembrada = "JYP108";

    private readonly FabricaApi _fabrica;
    private readonly SitioViajesFalso _sitio;

    public Fase2E2ETests(PostgresFixture postgres)
    {
        _fabrica = Fabricas.SharePoint(postgres);
        _sitio = _fabrica.Services.GetRequiredService<SitioViajesFalso>();
        _fabrica.AzureSoportes.Disponible = true;
        _fabrica.AzureSoportes.FallarSiempre = null;
        _sitio.FallarProximas(0);
    }

    private Task<ResultadoSincronizacion> CicloAsync() =>
        Sembrador.EnScopeAsync(_fabrica, sp => sp.GetRequiredService<SincronizadorSharePoint>().EjecutarCicloAsync());

    private Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> consulta) =>
        Sembrador.EnScopeAsync(_fabrica, sp => consulta(sp.GetRequiredService<AppDbContext>()));

    private async Task<(int Id, Guid Oid)> ConductorVinculadoAsync(string nombre, string cuenta)
    {
        var oid = Guid.NewGuid();
        var id = await DbAsync(async db =>
        {
            var c = new Conductor
            {
                Codigo = $"E{Random.Shared.Next(1_000_000, 9_999_999)}", NombreCompleto = nombre,
                Cedula = Random.Shared.Next(100_000_000, 999_999_999).ToString(), EntraObjectId = oid, CuentaMicrosoft = cuenta,
            };
            db.Conductores.Add(c);
            await db.SaveChangesAsync();
            return c.Id;
        });
        return (id, oid);
    }

    private int SoporteComo(Guid oid, int viajeItem, string tipo, decimal valor, string nombreFoto, byte[] foto)
    {
        var item = _sitio.CrearComo(oid, ListaSitio.Soportes, new Dictionary<string, object?>
        {
            [CamposSp.ViajeLookupId] = viajeItem, [CamposSp.Tipo] = tipo, [CamposSp.ValorConductor] = valor,
            [CamposSp.CapturadoEn] = "2026-11-02T13:45:10Z", [CamposSp.Listo] = true,
        });
        _sitio.Adjuntar(ListaSitio.Soportes, item, nombreFoto, foto);
        return item;
    }

    private Task<Soporte> SoporteAsync(int spItemId) =>
        DbAsync(db => db.Soportes.AsNoTracking().SingleAsync(s => s.SpItemId == spItemId));

    private static async Task<uint> VersionAsync(ClienteApi cliente, int viajeId, int soporteId)
    {
        var lista = await (await cliente.GetAsync($"/api/viajes/{viajeId}/soportes")).JsonAsync();
        return lista.GetProperty("soportes").EnumerateArray()
            .Single(s => s.GetProperty("id").GetInt32() == soporteId).GetProperty("version").GetUInt32();
    }

    [Fact]
    public async Task FlujoCompleto_AppSoportesRevisionYAprobacion_PublicaSoloEnLosElementosDeCadaConductor()
    {
        await CicloAsync(); // la lista Placas del falso ya tiene las placas sembradas
        var escriturasAntes = _sitio.Escrituras.Count;

        // 1. C01 (vinculado) crea su perfil y abre un viaje en JYP108 desde la app.
        var c01 = await ConductorVinculadoAsync("CONDUCTOR C01", "conductor1@ejemplo.com");
        var placaItem = (await _sitio.ListarPlacasAsync())[PlacaSembrada];
        var perfilC01 = _sitio.CrearComo(c01.Oid, ListaSitio.Perfiles, new Dictionary<string, object?>());
        var viajeItem = _sitio.CrearComo(c01.Oid, ListaSitio.Viajes, new Dictionary<string, object?>
        {
            [CamposSp.PlacaLookupId] = placaItem, [CamposSp.Origen] = "BUENAVENTURA", [CamposSp.Destino] = "MEDELLIN",
            [CamposSp.Cliente] = "CLIENTE EJEMPLO", [CamposSp.Manifiesto] = "MAN-E2E-01", [CamposSp.Flete] = 3_000_000,
            [CamposSp.AnticipoDeclarado] = 500_000, [CamposSp.FechaInicio] = "2026-11-01T05:00:00Z",
            [CamposSp.EstadoApp] = CamposSp.EstadoAppAbierto,
        });
        await CicloAsync();

        var viaje = await DbAsync(db => db.Viajes.AsNoTracking().Include(v => v.Vehiculo).SingleAsync(v => v.SpItemId == viajeItem));
        viaje.ConductorId.ShouldBe(c01.Id);
        viaje.Vehiculo!.Placa.ShouldBe(PlacaSembrada);
        viaje.Estado.ShouldBe(EstadoViaje.Abierto);
        (await DbAsync(db => db.PerfilesSharePoint.Where(p => p.ConductorId == c01.Id).Select(p => p.SpItemId).SingleAsync())).ShouldBe(perfilC01);
        var viajeId = viaje.Id;

        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (admin)
        {
            // 2. La administración registra un traslado de 500.000.
            var rTraslado = await admin.PostAsync($"/api/viajes/{viajeId}/traslados",
                new { fecha = "2026-11-01", valor = 500_000m, medio = "Transferencia", nota = (string?)null });
            rTraslado.StatusCode.ShouldBe(HttpStatusCode.Created, await rTraslado.Content.ReadAsStringAsync());

            // 3. C01 sube tres soportes: factura con QR, tiquete de peaje (Azure) y recibo informal.
            var cufe = ImagenesQr.Cufe("e2e-1");
            var llamadasAzureAntes = _fabrica.AzureSoportes.Llamadas.Count;
            var facturaItem = SoporteComo(c01.Oid, viajeItem, "FacturaElectronica", 52_000m, "factura.jpg",
                ImagenesQr.FotoConQr(ImagenesQr.TextoConClaves(total: 52_000m, cufe: cufe)));
            var fotoPeaje = ImagenesQr.FotoSinQr();
            _fabrica.AzureSoportes.Programar(fotoPeaje, new LecturaAzure(18_700m, "800197268-4", "PEAJE DE PRUEBA", new DateOnly(2026, 11, 2), 0.95m));
            var peajeItem = SoporteComo(c01.Oid, viajeItem, "TiquetePeaje", 18_700m, "peaje.jpg", fotoPeaje);
            var reciboItem = SoporteComo(c01.Oid, viajeItem, "ReciboInformal", 30_000m, "recibo.jpg", ImagenesQr.FotoSinQr(foto: "2"));
            await CicloAsync();

            var factura = await SoporteAsync(facturaItem);
            factura.Estado.ShouldBe(EstadoSoporte.Leido);
            factura.FuenteLectura.ShouldBe(FuenteLectura.QR);
            factura.ValorLeido.ShouldBe(52_000m);
            factura.Cufe.ShouldBe(cufe);
            (await DbAsync(db => db.AlertasViaje.CountAsync(a => a.SoporteId == factura.Id && (a.Codigo == "A04" || a.Codigo == "A16")))).ShouldBe(0);

            var peaje = await SoporteAsync(peajeItem);
            peaje.Estado.ShouldBe(EstadoSoporte.Leido);
            peaje.FuenteLectura.ShouldBe(FuenteLectura.Azure);
            peaje.ValorLeido.ShouldBe(18_700m);
            (await DbAsync(db => db.AlertasViaje.CountAsync(a => a.SoporteId == peaje.Id))).ShouldBe(0);

            var recibo = await SoporteAsync(reciboItem);
            recibo.Estado.ShouldBe(EstadoSoporte.Leido);
            recibo.FuenteLectura.ShouldBe(FuenteLectura.Ninguna);
            recibo.ValorLeido.ShouldBeNull();

            // Azure se llamó para el tiquete y, desde la fase 3, también para lo impreso de la factura (A08):
            // sus valores siguen saliendo del QR. El recibo no se lee.
            _fabrica.AzureSoportes.Llamadas.Count.ShouldBe(llamadasAzureAntes + 2);

            // 4. C01 edita el valor del recibo ya enviado: queda marcado y el snapshot conserva el original.
            var snapshotRecibo = recibo.SnapshotOriginal;
            _sitio.EditarComo(ListaSitio.Soportes, reciboItem, new Dictionary<string, object?> { [CamposSp.ValorConductor] = 45_000m });
            await CicloAsync();

            recibo = await SoporteAsync(reciboItem);
            recibo.EditadoDespuesDeEnviar.ShouldBeTrue();
            recibo.SnapshotOriginal.ShouldBe(snapshotRecibo);
            recibo.ValorConductor.ShouldBe(30_000m);
            var detalleEdicion = (await DbAsync(db => db.Auditoria
                .Where(a => a.Accion == AccionesAuditoria.SoporteEditadoDespuesDeEnviar && a.EntidadId == recibo.Id.ToString())
                .Select(a => a.Detalle).ToListAsync())).ShouldHaveSingleItem();
            detalleEdicion.ShouldNotBeNull();
            detalleEdicion.ShouldContain("30000");
            detalleEdicion.ShouldContain("45000");

            // 5. C02 (también vinculado, con su perfil) intenta un soporte en el viaje de C01.
            var c02 = await ConductorVinculadoAsync("CONDUCTOR C02", "conductor2@ejemplo.com");
            var perfilC02 = _sitio.CrearComo(c02.Oid, ListaSitio.Perfiles, new Dictionary<string, object?>());
            var escriturasEnViajeC01 = _sitio.Escrituras.Count(x => x.Lista == ListaSitio.Viajes && x.Id == viajeItem);
            var intrusoItem = SoporteComo(c02.Oid, viajeItem, "TiquetePeaje", 99_000m, "intruso.jpg", ImagenesQr.FotoSinQr(foto: "3"));
            await CicloAsync();

            (await DbAsync(db => db.Soportes.AnyAsync(s => s.SpItemId == intrusoItem))).ShouldBeFalse();
            (await DbAsync(db => db.Soportes.CountAsync(s => s.ViajeId == viajeId))).ShouldBe(3);
            _sitio.Campos(ListaSitio.Soportes, intrusoItem)[CamposSp.EstadoSistema].ShouldBe("Rechazado");
            _sitio.Campos(ListaSitio.Soportes, intrusoItem)[CamposSp.MotivoRechazo].ShouldBe("Este viaje no es tuyo.");
            (await DbAsync(db => db.Auditoria.CountAsync(a => a.Accion == AccionesAuditoria.SoporteSospechoso && a.EntidadId == viajeId.ToString() && !a.Exito)))
                .ShouldBe(1);
            _sitio.Escrituras.Count(x => x.Lista == ListaSitio.Viajes && x.Id == viajeItem).ShouldBe(escriturasEnViajeC01);

            // 6. La administración acepta la factura y el peaje (por su valor leído) y rechaza el recibo.
            (await admin.PostAsync($"/api/soportes/{factura.Id}/aceptar", new { version = await VersionAsync(admin, viajeId, factura.Id) }))
                .StatusCode.ShouldBe(HttpStatusCode.OK);
            (await admin.PostAsync($"/api/soportes/{peaje.Id}/aceptar", new { version = await VersionAsync(admin, viajeId, peaje.Id) }))
                .StatusCode.ShouldBe(HttpStatusCode.OK);
            (await admin.PostAsync($"/api/soportes/{recibo.Id}/rechazar",
                new { motivo = "El valor cambió después de enviarlo y el recibo no tiene datos del vendedor", version = await VersionAsync(admin, viajeId, recibo.Id) }))
                .StatusCode.ShouldBe(HttpStatusCode.OK);
            await CicloAsync();

            // 7. C01 envía el viaje a revisión con la foto de la planilla: pasa a EnRevision con la planilla en borrador.
            _sitio.Adjuntar(ListaSitio.Viajes, viajeItem, "planilla.jpg", ImagenesQr.FotoSinQr(foto: "4"));
            _sitio.EditarComo(ListaSitio.Viajes, viajeItem, new Dictionary<string, object?>
            {
                [CamposSp.EstadoApp] = CamposSp.EstadoAppEnviadoARevision, [CamposSp.FechaFin] = "2026-11-04T05:00:00Z",
            });
            await CicloAsync();

            var enRevision = await DbAsync(db => db.Viajes.AsNoTracking().Include(v => v.Planilla).SingleAsync(v => v.Id == viajeId));
            enRevision.Estado.ShouldBe(EstadoViaje.EnRevision);
            enRevision.Planilla.ShouldNotBeNull();
            enRevision.Planilla.EstadoRevision.ShouldBe(EstadoRevision.Pendiente);
            _sitio.Campos(ListaSitio.Viajes, viajeItem)[CamposSp.EstadoSistema].ShouldBe("EnRevision");

            // 8. La administración revisa el borrador en el procesador (el OCR falso leyó otro anticipo), lo guarda y aprueba.
            (await admin.PostAsync($"/api/viajes/{viajeId}/aprobar")).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity); // borrador sin revisar
            var rPlanilla = await admin.PostAsync("/api/planillas", new
            {
                viajeId, origen = "BUENAVENTURA", destino = "MEDELLIN", fechaInicial = "2026-11-01", fechaFinal = "2026-11-04",
                manifiesto = "MAN-E2E-01", flete = 3_000_000m, anticipo = 500_000m,
                gastos = new[]
                {
                    new { concepto = "Peajes", valor = 18_700m },
                    new { concepto = "ACPM", valor = 52_000m },
                    new { concepto = "Cargue", valor = 500_000m },
                },
            });
            rPlanilla.StatusCode.ShouldBe(HttpStatusCode.Created, await rPlanilla.Content.ReadAsStringAsync());

            // El panel compara Σ soportes aceptados con el total de la planilla.
            var totales = await (await admin.GetAsync($"/api/viajes/{viajeId}/soportes")).JsonAsync();
            totales.GetProperty("totalAceptado").GetDecimal().ShouldBe(70_700m);
            totales.GetProperty("totalPlanilla").GetDecimal().ShouldBe(570_700m);

            // Fase 3: el viaje de la app tiene alertas (p. ej. la factura a nombre de consumidor final, A07); se deciden antes.
            var rAprobar = await AprobacionPruebas.AprobarAsync(admin, viajeId);
            rAprobar.StatusCode.ShouldBe(HttpStatusCode.OK, await rAprobar.Content.ReadAsStringAsync());
            var aprobado = (await rAprobar.JsonAsync()).GetProperty("viaje");
            aprobado.GetProperty("estado").GetString().ShouldBe("Aprobado");
            // Fase 3: el viaje llegó de la app y se liquida con los soportes, no con la planilla:
            // soportes 70.700 + porcentaje 300.000 (10 % de 3.000.000) − traslados 500.000. El Cargue de la planilla no tiene soporte.
            aprobado.GetProperty("saldoViaje").GetDecimal().ShouldBe(-129_300m);

            (await (await admin.GetAsync($"/api/conductores/{c01.Id}")).JsonAsync()).GetProperty("saldo").GetDecimal().ShouldBe(-129_300m);
            await CicloAsync();

            // 9a. Lo publicado en los elementos de C01.
            var campoViaje = _sitio.Campos(ListaSitio.Viajes, viajeItem);
            campoViaje[CamposSp.IdSistema].ShouldBe((decimal)viajeId);
            campoViaje[CamposSp.EstadoSistema].ShouldBe("Aprobado");
            // Fase 3: la misma conciliación del cierre (soportes + porcentaje + justificado − traslados).
            campoViaje[CamposSp.SaldoEstimado].ShouldBe(-129_300m);
            campoViaje[CamposSp.TrasladosResumen].ShouldBe("01/11/2026 · $500.000 · Transferencia");
            campoViaje[CamposSp.MensajeSistema].ShouldBe("Viaje aprobado. Saldo del viaje: Debes $129.300.");

            var campoFactura = _sitio.Campos(ListaSitio.Soportes, facturaItem);
            campoFactura[CamposSp.IdSistema].ShouldBe((decimal)factura.Id);
            campoFactura[CamposSp.EstadoSistema].ShouldBe("Aceptado");
            campoFactura[CamposSp.ValorLeido].ShouldBe(52_000m);
            campoFactura[CamposSp.MotivoRechazo].ShouldBeNull();

            var campoPeaje = _sitio.Campos(ListaSitio.Soportes, peajeItem);
            campoPeaje[CamposSp.EstadoSistema].ShouldBe("Aceptado");
            campoPeaje[CamposSp.ProveedorLeido].ShouldBe("PEAJE DE PRUEBA · NIT 800197268-4");

            var campoRecibo = _sitio.Campos(ListaSitio.Soportes, reciboItem);
            campoRecibo[CamposSp.EstadoSistema].ShouldBe("Rechazado");
            campoRecibo[CamposSp.MotivoRechazo].ShouldBe("El valor cambió después de enviarlo y el recibo no tiene datos del vendedor");
            campoRecibo[CamposSp.ValorConductor].ShouldBe(45_000m); // lo que editó el conductor sigue ahí; el sistema conserva 30.000

            var campoPerfil = _sitio.Campos(ListaSitio.Perfiles, perfilC01);
            campoPerfil[CamposSp.IdSistema].ShouldBe((decimal)c01.Id);
            campoPerfil[CamposSp.SaldoActual].ShouldBe(-129_300m);
            campoPerfil[CamposSp.SaldoTexto].ShouldBe("Debes $129.300");
            ((string)campoPerfil[CamposSp.UltimosMovimientos]!).ShouldContain("Cierre de viaje · −$129.300 · saldo: Debes $129.300");

            // 9b. Ningún elemento de C02 recibió datos de C01.
            var elementosC01 = new HashSet<(ListaSitio, int)>
            {
                (ListaSitio.Perfiles, perfilC01), (ListaSitio.Viajes, viajeItem),
                (ListaSitio.Soportes, facturaItem), (ListaSitio.Soportes, peajeItem), (ListaSitio.Soportes, reciboItem),
            };
            var escrituras = _sitio.Escrituras.Skip(escriturasAntes).Where(x => x.Lista != ListaSitio.Placas).ToList();
            var aC02 = escrituras.Where(x => _sitio.Autor(x.Lista, x.Id) == c02.Oid).ToList();
            escrituras.Where(x => elementosC01.Contains((x.Lista, x.Id))).ShouldAllBe(x => _sitio.Autor(x.Lista, x.Id) == c01.Oid);
            aC02.Select(x => (x.Lista, x.Id)).Distinct().ShouldBeSubsetOf([(ListaSitio.Perfiles, perfilC02), (ListaSitio.Soportes, intrusoItem)]);
            aC02.Where(x => x.Lista == ListaSitio.Perfiles && x.Campos.ContainsKey(CamposSp.IdSistema))
                .ShouldAllBe(x => Equals(x.Campos[CamposSp.IdSistema], (decimal)c02.Id));
            foreach (var escritura in aC02)
            {
                foreach (var valor in escritura.Campos.Values.OfType<string>())
                {
                    valor.ShouldNotContain("129.300");
                    valor.ShouldNotContain("500.000");
                }
                escritura.Campos.Values.ShouldNotContain(-129_300m);
            }

            var campoIntruso = _sitio.Campos(ListaSitio.Soportes, intrusoItem);
            campoIntruso.GetValueOrDefault(CamposSp.IdSistema).ShouldBeNull();
            campoIntruso.GetValueOrDefault(CamposSp.ValorLeido).ShouldBeNull();
            campoIntruso.GetValueOrDefault(CamposSp.ProveedorLeido).ShouldBeNull();

            var campoPerfilC02 = _sitio.Campos(ListaSitio.Perfiles, perfilC02);
            campoPerfilC02[CamposSp.SaldoActual].ShouldBe(0m);
            campoPerfilC02[CamposSp.SaldoTexto].ShouldBe("Estás a paz y salvo");

            // Las escrituras propias vuelven en el delta y no cambian nada.
            await CicloAsync();
            (await DbAsync(db => db.PublicacionesPendientes.CountAsync(p => (p.ConductorId == c01.Id || p.ConductorId == c02.Id) && p.PublicadoEn == null)))
                .ShouldBe(0);
            (await SoporteAsync(facturaItem)).EditadoDespuesDeEnviar.ShouldBeFalse();
            (await SoporteAsync(peajeItem)).EditadoDespuesDeEnviar.ShouldBeFalse();
        }
    }
}
