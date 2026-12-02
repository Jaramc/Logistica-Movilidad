using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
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

/// <summary>Bloque 6 de la fase 2: lectura de soportes (QR, Azure falso y marcas) después de la ingesta.</summary>
[Collection(ColeccionIntegracion.Nombre)]
public class LecturaSoportesIntegracionTests
{
    private readonly FabricaApi _fabrica;
    private readonly SitioViajesFalso _sitio;
    private readonly AzureSoportesFalso _azure;

    public LecturaSoportesIntegracionTests(PostgresFixture postgres)
    {
        _fabrica = Fabricas.SharePoint(postgres);
        _sitio = _fabrica.Services.GetRequiredService<SitioViajesFalso>();
        _azure = _fabrica.AzureSoportes;
        _azure.Disponible = true;
        _azure.PorDefecto = null;
        _azure.FallarUnaVez = null;
        _azure.FallarSiempre = null;
    }

    private Task<ResultadoSincronizacion> CicloAsync() =>
        Sembrador.EnScopeAsync(_fabrica, sp => sp.GetRequiredService<SincronizadorSharePoint>().EjecutarCicloAsync());

    private Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> consulta) =>
        Sembrador.EnScopeAsync(_fabrica, sp => consulta(sp.GetRequiredService<AppDbContext>()));

    /// <summary>Conductor vinculado con un viaje abierto ya ingresado.</summary>
    private async Task<(Guid Oid, int ConductorId, int ViajeItem)> ViajeAsync()
    {
        var oid = Guid.NewGuid();
        var letras = string.Concat(Enumerable.Range(0, 3).Select(_ => (char)('A' + Random.Shared.Next(26))));
        var placa = $"{letras}{Random.Shared.Next(0, 1000):000}";
        var conductorId = await DbAsync(async db =>
        {
            var c = new Conductor
            {
                Codigo = $"L{Random.Shared.Next(1_000_000, 9_999_999)}", NombreCompleto = "CONDUCTOR LECTURA",
                Cedula = Random.Shared.Next(100_000_000, 999_999_999).ToString(), EntraObjectId = oid,
            };
            db.Conductores.Add(c);
            db.Vehiculos.Add(new Vehiculo { Placa = placa });
            await db.SaveChangesAsync();
            return c.Id;
        });
        var placaItem = await _sitio.CrearPlacaAsync(placa);
        var viajeItem = _sitio.CrearComo(oid, ListaSitio.Viajes, new Dictionary<string, object?>
        {
            [CamposSp.PlacaLookupId] = placaItem, [CamposSp.Origen] = "BOGOTA", [CamposSp.Destino] = "CALI",
            [CamposSp.Cliente] = "CLIENTE", [CamposSp.Flete] = 1_000_000, [CamposSp.FechaInicio] = "2026-11-01T05:00:00Z",
            [CamposSp.EstadoApp] = CamposSp.EstadoAppAbierto,
        });
        await CicloAsync();
        return (oid, conductorId, viajeItem);
    }

    private int Soporte_(Guid oid, int viajeItem, string tipo, decimal valor, params byte[][] fotos)
    {
        var item = _sitio.CrearComo(oid, ListaSitio.Soportes, new Dictionary<string, object?>
        {
            [CamposSp.ViajeLookupId] = viajeItem, [CamposSp.Tipo] = tipo, [CamposSp.ValorConductor] = valor, [CamposSp.Listo] = true,
        });
        for (var i = 0; i < fotos.Length; i++) _sitio.Adjuntar(ListaSitio.Soportes, item, $"foto{i}.jpg", fotos[i]);
        return item;
    }

    private Task<Soporte> SoporteAsync(int spItemId) =>
        DbAsync(db => db.Soportes.AsNoTracking().SingleAsync(s => s.SpItemId == spItemId));

    /// <summary>Alertas vigentes del soporte (fase 3: las marcas de la fase 2 ahora son alertas).</summary>
    private Task<List<AlertaViaje>> AlertasAsync(int spItemId) =>
        DbAsync(db => db.AlertasViaje.AsNoTracking()
            .Where(a => a.Soporte!.SpItemId == spItemId && a.Estado != EstadoAlerta.Resuelta).OrderBy(a => a.Codigo).ToListAsync());

    private async Task<List<string>> CodigosAsync(int spItemId) => (await AlertasAsync(spItemId)).Select(a => a.Codigo).ToList();

    [Fact]
    public async Task FacturaConQr_SeLeePorQr_YAzureSoloLeeLoImpreso()
    {
        var (oid, conductorId, viajeItem) = await ViajeAsync();
        var cufe = ImagenesQr.Cufe($"qr-{Guid.NewGuid()}");
        var foto = ImagenesQr.FotoConQr(ImagenesQr.TextoConClaves(total: 18_700m, cufe: cufe));
        // Lo impreso no coincide con el QR: los valores del soporte siguen siendo los del QR.
        _azure.Programar(foto, new LecturaAzure(19_700m, "800.197.268-4", "OTRO", new DateOnly(2026, 11, 3), 0.9m));
        var item = Soporte_(oid, viajeItem, "FacturaElectronica", 18_700m, foto);
        var llamadasAntes = _azure.Llamadas.Count;

        var resultado = await CicloAsync();

        var s = await SoporteAsync(item);
        s.Estado.ShouldBe(EstadoSoporte.Leido);
        s.FuenteLectura.ShouldBe(FuenteLectura.QR);
        s.ValorLeido.ShouldBe(18_700m);
        s.NitProveedor.ShouldBe("900123456");
        s.DvProveedor.ShouldBe("8");
        s.Cufe.ShouldBe(cufe);
        s.ConfianzaLectura.ShouldBe(1m);
        (await CodigosAsync(item)).ShouldNotContain("A04");
        _azure.Llamadas.Count.ShouldBe(llamadasAntes + 1); // fase 3: lectura doble para A08
        s.ValorImpreso.ShouldBe(19_700m);
        s.NitImpreso.ShouldBe("800197268");
        s.FechaImpresa.ShouldBe(new DateOnly(2026, 11, 3));
        // La lectura reevalúa en la misma transacción: el QR no coincide con lo impreso (A08).
        var a08 = await DbAsync(db => db.AlertasViaje.AsNoTracking().SingleAsync(x => x.SoporteId == s.Id && x.Codigo == "A08"));
        a08.Nivel.ShouldBe(NivelAlerta.Roja);
        a08.Detalle.ShouldContain("$18.700 en el QR, $19.700 impreso");
        resultado.SoportesLeidos.ShouldBeGreaterThanOrEqualTo(1);
        (await DbAsync(db => db.PublicacionesPendientes.CountAsync(p => p.ConductorId == conductorId && p.Motivo == "SoporteLeido"))).ShouldBe(1);
    }

    [Fact]
    public async Task TiqueteSinQr_SeLeeConAzure()
    {
        var (oid, _, viajeItem) = await ViajeAsync();
        var foto = ImagenesQr.FotoSinQr();
        _azure.Programar(foto, new LecturaAzure(18_700m, "800.197.268-4", "PEAJE DE PRUEBA", new DateOnly(2026, 11, 2), 0.912345m));
        var item = Soporte_(oid, viajeItem, "TiquetePeaje", 18_700m, foto);

        await CicloAsync();

        var s = await SoporteAsync(item);
        s.Estado.ShouldBe(EstadoSoporte.Leido);
        s.FuenteLectura.ShouldBe(FuenteLectura.Azure);
        s.ValorLeido.ShouldBe(18_700m);
        s.NitProveedor.ShouldBe("800197268");
        s.DvProveedor.ShouldBe("4");
        s.NombreProveedor.ShouldBe("PEAJE DE PRUEBA");
        s.ConfianzaLectura.ShouldBe(0.9123m);
        s.Cufe.ShouldBeNull();
        _azure.Llamadas.ShouldContain(TipoSoporte.TiquetePeaje);
    }

    [Fact]
    public async Task QrSoloConUrl_ConservaElCufeYCompletaConAzure()
    {
        var (oid, _, viajeItem) = await ViajeAsync();
        var cufe = ImagenesQr.Cufe($"url-{Guid.NewGuid()}");
        var foto = ImagenesQr.FotoConQr(ImagenesQr.Url(cufe));
        _azure.Programar(foto, new LecturaAzure(52_000m, "900123456", "PROVEEDOR UNO", null, 0.8m));
        var item = Soporte_(oid, viajeItem, "FacturaElectronica", 52_000m, foto);

        await CicloAsync();

        var s = await SoporteAsync(item);
        s.FuenteLectura.ShouldBe(FuenteLectura.Azure);
        s.Cufe.ShouldBe(cufe);
        s.ValorLeido.ShouldBe(52_000m);
        s.NitProveedor.ShouldBe("900123456");
        s.DvProveedor.ShouldBe("8"); // calculado
    }

    [Fact]
    public async Task ReciboInformal_QuedaLeidoSinLectura()
    {
        var (oid, _, viajeItem) = await ViajeAsync();
        var llamadasAntes = _azure.Llamadas.Count;
        var item = Soporte_(oid, viajeItem, "ReciboInformal", 30_000m, ImagenesQr.FotoSinQr());

        await CicloAsync();

        var s = await SoporteAsync(item);
        s.Estado.ShouldBe(EstadoSoporte.Leido);
        s.FuenteLectura.ShouldBe(FuenteLectura.Ninguna);
        s.ValorLeido.ShouldBeNull();
        _azure.Llamadas.Count.ShouldBe(llamadasAntes);
    }

    [Fact]
    public async Task AzureNoDisponible_QuedaLeidoSinLectura()
    {
        _azure.Disponible = false;
        try
        {
            var (oid, _, viajeItem) = await ViajeAsync();
            var item = Soporte_(oid, viajeItem, "ReciboPOS", 12_000m, ImagenesQr.FotoSinQr());

            await CicloAsync();

            var s = await SoporteAsync(item);
            s.Estado.ShouldBe(EstadoSoporte.Leido);
            s.FuenteLectura.ShouldBe(FuenteLectura.Ninguna);
        }
        finally
        {
            _azure.Disponible = true;
        }
    }

    [Fact]
    public async Task AzureConFalloTransitorio_SeReintentaEnElSiguienteCiclo()
    {
        var (oid, _, viajeItem) = await ViajeAsync();
        var foto = ImagenesQr.FotoSinQr();
        _azure.Programar(foto, new LecturaAzure(12_000m, null, "TIENDA", null, 0.7m));
        _azure.FallarUnaVez = new Azure.RequestFailedException(503, "No disponible");
        var item = Soporte_(oid, viajeItem, "ReciboPOS", 12_000m, foto);

        await CicloAsync();
        (await SoporteAsync(item)).Estado.ShouldBe(EstadoSoporte.Recibido);

        await CicloAsync();
        var s = await SoporteAsync(item);
        s.Estado.ShouldBe(EstadoSoporte.Leido);
        s.FuenteLectura.ShouldBe(FuenteLectura.Azure);
        s.ValorLeido.ShouldBe(12_000m);
    }

    [Fact]
    public async Task Alertas_FotoRepetida_CufeRepetido_YValorDistinto()
    {
        var (oid, _, viajeItem) = await ViajeAsync();
        var cufe = ImagenesQr.Cufe($"marcas-{Guid.NewGuid()}");
        var texto = ImagenesQr.TextoConClaves(total: 50_000m, cufe: cufe); // A y B: mismo CUFE y mismo número

        var foto = ImagenesQr.FotoSinQr();
        _azure.Programar(foto, new LecturaAzure(20_000m, null, "TIENDA", null, 0.9m));
        var primero = Soporte_(oid, viajeItem, "ReciboPOS", 20_000m, foto);
        var mismaFoto = Soporte_(oid, viajeItem, "ReciboPOS", 20_500m, foto);              // dentro de la tolerancia

        var facturaA = Soporte_(oid, viajeItem, "FacturaElectronica", 50_000m, ImagenesQr.FotoConQr(texto, margen: 100));
        var facturaB = Soporte_(oid, viajeItem, "FacturaElectronica", 50_000m, ImagenesQr.FotoConQr(texto, margen: 200)); // otra foto, mismo CUFE
        var valorDistinto = Soporte_(oid, viajeItem, "FacturaElectronica", 60_000m,
            ImagenesQr.FotoConQr(ImagenesQr.TextoConClaves(total: 58_000m, cufe: ImagenesQr.Cufe($"otro-{Guid.NewGuid()}"))));

        await CicloAsync();

        // FotoSinQr genera fotos casi iguales en todas las pruebas y la base es compartida: A05 puede
        // aparecer por fotos de otras pruebas, así que aquí solo se miran A04 y A16.
        (await CodigosAsync(primero)).ShouldNotContain("A04");
        var repetida = await AlertasAsync(mismaFoto);
        repetida.Single(a => a.Codigo == "A04").Detalle.ShouldContain("misma foto que el soporte #");
        repetida.ShouldNotContain(a => a.Codigo == "A16"); // 500 de diferencia: dentro de la tolerancia

        (await CodigosAsync(facturaA)).ShouldNotContain("A04");
        var cufeRepetido = await AlertasAsync(facturaB);
        cufeRepetido.Single(a => a.Codigo == "A04").Detalle.ShouldContain("mismo CUFE que el soporte #");

        var distinto = await SoporteAsync(valorDistinto);
        var a16 = (await AlertasAsync(valorDistinto)).Single(a => a.Codigo == "A16");
        a16.Detalle.ShouldBe($"Soporte #{distinto.Id}: el conductor escribió $60.000 y se leyó $58.000.");
        distinto.Estado.ShouldBe(EstadoSoporte.Leido); // las alertas no bloquean
    }

    [Fact]
    public async Task FechaYNumeroDeFactura_SeGuardanYLaFechaFueraDelViajeSeMarca()
    {
        var (oid, _, viajeItem) = await ViajeAsync(); // FechaInicio 2026-11-01, abierto (fin = hoy)
        string Cufe() => ImagenesQr.Cufe($"fecha-{Guid.NewGuid()}");

        var dentro = Soporte_(oid, viajeItem, "FacturaElectronica", 10_000m,
            ImagenesQr.FotoConQr(ImagenesQr.TextoConClaves(total: 10_000m, cufe: Cufe(), numero: "FE100", fecha: "2026-11-02")));
        var unDiaAntes = Soporte_(oid, viajeItem, "FacturaElectronica", 10_000m,
            ImagenesQr.FotoConQr(ImagenesQr.TextoConClaves(total: 10_000m, cufe: Cufe(), numero: "FE101", fecha: "2026-10-31")));
        var dosDiasAntes = Soporte_(oid, viajeItem, "FacturaElectronica", 10_000m,
            ImagenesQr.FotoConQr(ImagenesQr.TextoConClaves(total: 10_000m, cufe: Cufe(), numero: "FE102", fecha: "2026-10-30")));
        var futura = Soporte_(oid, viajeItem, "FacturaElectronica", 10_000m,
            ImagenesQr.FotoConQr(ImagenesQr.TextoConClaves(total: 10_000m, cufe: Cufe(), numero: "FE103", fecha: "2027-01-15")));

        var fotoAzure = ImagenesQr.FotoSinQr();
        _azure.Programar(fotoAzure, new LecturaAzure(10_000m, null, "TIENDA", new DateOnly(2026, 10, 1), 0.9m, "POS-7"));
        var porAzure = Soporte_(oid, viajeItem, "ReciboPOS", 10_000m, fotoAzure);

        await CicloAsync();

        var s = await SoporteAsync(dentro);
        s.FechaFactura.ShouldBe(new DateOnly(2026, 11, 2));
        s.NumeroFactura.ShouldBe("FE100");
        (await CodigosAsync(dentro)).ShouldNotContain("A06");
        (await CodigosAsync(unDiaAntes)).ShouldNotContain("A06"); // un día de tolerancia

        var antes = await SoporteAsync(dosDiasAntes);
        (await AlertasAsync(dosDiasAntes)).Single(a => a.Codigo == "A06").Detalle
            .ShouldBe($"Soporte #{antes.Id}: la factura es del 30/10/2026 y el viaje va del 01/11/2026 a hoy.");
        (await CodigosAsync(futura)).ShouldContain("A06");

        var azure = await SoporteAsync(porAzure);
        azure.FechaFactura.ShouldBe(new DateOnly(2026, 10, 1));
        azure.NumeroFactura.ShouldBe("POS-7");
        (await CodigosAsync(porAzure)).ShouldContain("A06");
    }

    [Fact]
    public async Task LecturaDoble_AzureRechazaLoImpreso_QuedaLeidaPorQrYAlertaSinComparar()
    {
        var (oid, _, viajeItem) = await ViajeAsync();
        var foto = ImagenesQr.FotoConQr(ImagenesQr.TextoConClaves(total: 18_700m, cufe: ImagenesQr.Cufe($"qr-{Guid.NewGuid()}")));
        _azure.Programar(foto, null); // rechazo permanente (4xx)
        var item = Soporte_(oid, viajeItem, "FacturaElectronica", 18_700m, foto);

        await CicloAsync();

        var s = await SoporteAsync(item);
        s.Estado.ShouldBe(EstadoSoporte.Leido);
        s.FuenteLectura.ShouldBe(FuenteLectura.QR);
        s.ValorLeido.ShouldBe(18_700m);
        s.IntentosLectura.ShouldBe(0);
        s.QrSinComparar.ShouldBeTrue();
        var a08 = await DbAsync(db => db.AlertasViaje.AsNoTracking().SingleAsync(a => a.SoporteId == s.Id && a.Codigo == "A08"));
        a08.Clave.ShouldBe($"A08:sincomparar:{s.Id}");
        a08.Nivel.ShouldBe(NivelAlerta.Amarilla);
        a08.Detalle.ShouldBe("No se pudo comparar el QR con lo impreso.");
    }

    [Fact]
    public async Task LecturaDoble_FalloTransitorio_SeReintentaConElMismoContadorYLuegoCompara()
    {
        var (oid, _, viajeItem) = await ViajeAsync();
        var foto = ImagenesQr.FotoConQr(ImagenesQr.TextoConClaves(total: 18_700m, cufe: ImagenesQr.Cufe($"qr-{Guid.NewGuid()}")));
        _azure.Programar(foto, new LecturaAzure(18_700m, "900.123.456-8", "PROVEEDOR", null, 0.9m));
        var item = Soporte_(oid, viajeItem, "FacturaElectronica", 18_700m, foto);
        _azure.FallarUnaVez = new Azure.RequestFailedException(503, "No disponible");

        await CicloAsync();

        var pendiente = await SoporteAsync(item);
        pendiente.Estado.ShouldBe(EstadoSoporte.Recibido); // se reintenta todo en el siguiente ciclo
        pendiente.IntentosLectura.ShouldBe(1);

        await CicloAsync();

        var s = await SoporteAsync(item);
        s.Estado.ShouldBe(EstadoSoporte.Leido);
        s.FuenteLectura.ShouldBe(FuenteLectura.QR);
        s.IntentosLectura.ShouldBe(1);
        s.ValorImpreso.ShouldBe(18_700m);
        s.QrSinComparar.ShouldBeFalse();
        (await DbAsync(db => db.AlertasViaje.CountAsync(a => a.SoporteId == s.Id && a.Codigo == "A08"))).ShouldBe(0);
    }

    [Fact]
    public async Task LecturaDoble_FallosTransitoriosHastaElTope_QuedaLeidaPorQrYAlertaSinComparar()
    {
        var (oid, _, viajeItem) = await ViajeAsync();
        var foto = ImagenesQr.FotoConQr(ImagenesQr.TextoConClaves(total: 18_700m, cufe: ImagenesQr.Cufe($"qr-{Guid.NewGuid()}")));
        _azure.FallarSiempre = new Azure.RequestFailedException(503, "No disponible");
        try
        {
            var item = Soporte_(oid, viajeItem, "FacturaElectronica", 18_700m, foto);
            await CicloAsync();
            (await SoporteAsync(item)).IntentosLectura.ShouldBe(1);
            await DbAsync(db => db.Soportes.Where(s => s.SpItemId == item)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.IntentosLectura, LectorSoportes.MaximoIntentos - 1)));

            await CicloAsync();

            var s = await SoporteAsync(item);
            s.Estado.ShouldBe(EstadoSoporte.Leido);
            s.IntentosLectura.ShouldBe(LectorSoportes.MaximoIntentos);
            s.FuenteLectura.ShouldBe(FuenteLectura.QR); // no se pierde lo que dio el QR
            s.ValorLeido.ShouldBe(18_700m);
            s.QrSinComparar.ShouldBeTrue();
            (await CodigosAsync(item)).ShouldNotContain("A17"); // no se pierde la lectura del QR
            (await DbAsync(db => db.AlertasViaje.AsNoTracking().SingleAsync(a => a.SoporteId == s.Id && a.Codigo == "A08")))
                .Clave.ShouldBe($"A08:sincomparar:{s.Id}");
        }
        finally
        {
            _azure.FallarSiempre = null;
        }
    }

    [Fact]
    public async Task AzureConFallosTransitorios_AlDecimoIntentoQuedaLeidoSinLecturaConMarca()
    {
        var (oid, conductorId, viajeItem) = await ViajeAsync();
        _azure.FallarSiempre = new Azure.RequestFailedException(503, "No disponible");
        try
        {
            var item = Soporte_(oid, viajeItem, "TiquetePeaje", 9_000m, ImagenesQr.FotoSinQr());

            for (var ciclo = 1; ciclo < LectorSoportes.MaximoIntentos; ciclo++)
            {
                await CicloAsync();
            }
            var casi = await SoporteAsync(item);
            casi.Estado.ShouldBe(EstadoSoporte.Recibido);
            casi.IntentosLectura.ShouldBe(LectorSoportes.MaximoIntentos - 1);

            await CicloAsync();

            var s = await SoporteAsync(item);
            s.Estado.ShouldBe(EstadoSoporte.Leido);
            s.IntentosLectura.ShouldBe(LectorSoportes.MaximoIntentos);
            s.FuenteLectura.ShouldBe(FuenteLectura.Ninguna);
            s.ValorLeido.ShouldBeNull();
            var a17 = (await AlertasAsync(item)).ShouldHaveSingleItem();
            a17.Codigo.ShouldBe("A17");
            a17.Nivel.ShouldBe(NivelAlerta.Amarilla);
            a17.Detalle.ShouldBe($"Soporte #{s.Id}: no se pudo leer después de todos los intentos; revísalo a mano.");
            (await DbAsync(db => db.PublicacionesPendientes.CountAsync(p => p.ConductorId == conductorId && p.Motivo == "SoporteLeido"))).ShouldBe(1);

            await CicloAsync(); // ya no se reintenta
            (await SoporteAsync(item)).IntentosLectura.ShouldBe(LectorSoportes.MaximoIntentos);
        }
        finally
        {
            _azure.FallarSiempre = null;
        }
    }

    [Fact]
    public async Task Lector_TomaPrimeroLosDeMenosIntentos()
    {
        var (oid, _, viajeItem) = await ViajeAsync();
        _azure.FallarSiempre = new Azure.RequestFailedException(503, "No disponible");
        int atascado, nuevo;
        try
        {
            atascado = Soporte_(oid, viajeItem, "ReciboPOS", 5_000m, ImagenesQr.FotoSinQr());
            nuevo = Soporte_(oid, viajeItem, "ReciboPOS", 6_000m, ImagenesQr.FotoSinQr());
            await CicloAsync(); // los dos quedan en Recibido con un intento
        }
        finally
        {
            _azure.FallarSiempre = null;
        }
        await DbAsync(db => db.Soportes.Where(s => s.SpItemId == atascado).ExecuteUpdateAsync(u => u.SetProperty(s => s.IntentosLectura, 5)));
        await DbAsync(db => db.Soportes.Where(s => s.SpItemId == nuevo).ExecuteUpdateAsync(u => u.SetProperty(s => s.IntentosLectura, 0)));
        // Que no haya otros pendientes delante (de otras pruebas) con menos intentos.
        await DbAsync(db => db.Soportes.Where(s => s.Estado == EstadoSoporte.Recibido && s.SpItemId != atascado && s.SpItemId != nuevo)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.IntentosLectura, 9)));

        var leidos = await Sembrador.EnScopeAsync(_fabrica, sp => sp.GetRequiredService<LectorSoportes>().LeerPendientesAsync(1));

        leidos.ShouldBe(1);
        (await SoporteAsync(nuevo)).Estado.ShouldBe(EstadoSoporte.Leido);       // el de menos intentos primero, aunque sea posterior
        (await SoporteAsync(atascado)).Estado.ShouldBe(EstadoSoporte.Recibido);
    }
}
