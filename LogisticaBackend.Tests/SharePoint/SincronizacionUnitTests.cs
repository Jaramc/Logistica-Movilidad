using LogisticaBackend.Domain.Entities;
using LogisticaBackend.DTOs;
using LogisticaBackend.SharePoint;
using LogisticaBackend.SharePoint.Sincronizacion;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Shouldly;

namespace LogisticaBackend.Tests.SharePoint;

/// <summary>Bloque 5 de la fase 2: piezas de la sincronización que no necesitan base de datos.</summary>
public class SincronizacionUnitTests
{
    private static Dictionary<string, object?> Campos(decimal valor = 18_700m) => new()
    {
        [CamposSp.ViajeLookupId] = 12m,
        [CamposSp.Tipo] = "TiquetePeaje",
        [CamposSp.ValorConductor] = valor,
        [CamposSp.Nota] = "  Peaje  ",
        // Campos del backend: nunca entran en el snapshot ni en la huella.
        [CamposSp.EstadoSistema] = "Recibido",
        [CamposSp.ValorLeido] = 18_700m,
        [CamposSp.IdSistema] = 7m,
    };

    // ------------------------------------------------------------------ snapshot y huella

    [Fact]
    public void Huella_IgnoraLosCamposDelBackend()
    {
        var antes = Campos();
        var despues = Campos();
        despues[CamposSp.EstadoSistema] = "Aceptado";
        despues[CamposSp.ValorLeido] = 99_999m;
        despues[CamposSp.MotivoRechazo] = "x";

        SnapshotSoporte.Huella(despues, ["foto.jpg"]).ShouldBe(SnapshotSoporte.Huella(antes, ["foto.jpg"]));
    }

    [Fact]
    public void Huella_CambiaConUnCampoDeLaAppOConLosAdjuntos()
    {
        var base_ = SnapshotSoporte.Huella(Campos(), ["foto.jpg"]);
        SnapshotSoporte.Huella(Campos(87_000m), ["foto.jpg"]).ShouldNotBe(base_);
        SnapshotSoporte.Huella(Campos(), ["foto.jpg", "otra.jpg"]).ShouldNotBe(base_);
        SnapshotSoporte.Huella(Campos(), ["otra.jpg"]).ShouldNotBe(base_);
    }

    [Fact]
    public void Huella_NoDependeDeLaEscalaDelDecimalNiDelOrdenNiDeEspacios()
    {
        var a = Campos(18_700m);
        var b = Campos(18_700.00m);
        b[CamposSp.Nota] = "Peaje";
        SnapshotSoporte.Huella(a, ["b.jpg", "a.jpg"]).ShouldBe(SnapshotSoporte.Huella(b, ["a.jpg", "b.jpg"]));
    }

    [Fact]
    public void Snapshot_GuardaSoloCamposDeLaAppYHashes_YDetectaCambios()
    {
        var snapshot = SnapshotSoporte.Crear(Campos(), [new AdjuntoRecibido("foto.jpg", new string('a', 64))]);

        snapshot.ShouldNotContain(CamposSp.EstadoSistema);
        snapshot.ShouldNotContain(CamposSp.ValorLeido);
        SnapshotSoporte.HashesOriginales(snapshot).ShouldBe(new HashSet<string> { new('a', 64) });

        SnapshotSoporte.CamposCambiados(snapshot, Campos()).ShouldBeEmpty();
        var conEscriturasDelBackend = Campos();
        conEscriturasDelBackend[CamposSp.EstadoSistema] = "Rechazado";
        SnapshotSoporte.CamposCambiados(snapshot, conEscriturasDelBackend).ShouldBeEmpty();
        SnapshotSoporte.CamposCambiados(snapshot, Campos(87_000m)).ShouldBe([CamposSp.ValorConductor]);
    }

    [Fact]
    public void Listo_EntraEnLaHuellaYEnElSnapshot()
    {
        var listo = new Dictionary<string, object?>(Campos()) { [CamposSp.Listo] = true };
        var noListo = new Dictionary<string, object?>(Campos()) { [CamposSp.Listo] = false };
        SnapshotSoporte.Huella(listo, ["foto.jpg"]).ShouldNotBe(SnapshotSoporte.Huella(noListo, ["foto.jpg"]));

        var snapshot = SnapshotSoporte.Crear(listo, [new AdjuntoRecibido("foto.jpg", new string('a', 64))]);
        SnapshotSoporte.CamposCambiados(snapshot, listo).ShouldBeEmpty();
        SnapshotSoporte.CamposCambiados(snapshot, noListo).ShouldBe([CamposSp.Listo]);
    }

    [Fact]
    public void SnapshotSinUnCampo_NoLoCompara()
    {
        // Un snapshot guardado antes de que existiera Listo no marca el soporte como editado.
        var anterior = SnapshotSoporte.Crear(Campos(), [new AdjuntoRecibido("foto.jpg", new string('a', 64))])
            .Replace($",\"{CamposSp.Listo}\":null", "", StringComparison.Ordinal);
        anterior.ShouldNotContain(CamposSp.Listo);
        SnapshotSoporte.CamposCambiados(anterior, new Dictionary<string, object?>(Campos()) { [CamposSp.Listo] = true }).ShouldBeEmpty();
        SnapshotSoporte.CamposCambiados(anterior, new Dictionary<string, object?>(Campos(87_000m)) { [CamposSp.Listo] = true })
            .ShouldBe([CamposSp.ValorConductor]);
    }

    // ------------------------------------------------------------------ planilla en borrador

    private static Viaje ViajeDePrueba() => new()
    {
        Id = 9, Origen = "BOGOTA", Destino = "MEDELLIN", Manifiesto = "MAN-1", Flete = 1_500_000m, AnticipoDeclarado = 500_000m,
        FechaInicio = new DateOnly(2026, 11, 1), FechaFin = new DateOnly(2026, 11, 4),
    };

    [Fact]
    public void PlanillaDesdeApp_CompletaConElViajeLoQueElOcrNoTrae()
    {
        var ocr = new PlanillaOcrDataDto(null, null, null, 0m, 0m, 0m, 0m,
            [new GastoDetalleOcrDto("Peaje Pescadero", 45_000m), new GastoDetalleOcrDto("ACPM", 1_000_000m, CategoriaPropuesta: "NO EXISTE")]);

        var p = PlanillaDesdeApp.Crear(ocr, ViajeDePrueba(), "JYP108", "  conductor   uno ", 10_000m, 60, new DateTime(2026, 11, 5, 0, 0, 0, DateTimeKind.Utc));

        p.ViajeId.ShouldBe(9);
        p.Placa.ShouldBe("JYP108");
        p.Conductor.ShouldBe("CONDUCTOR UNO");
        p.Origen.ShouldBe("BOGOTA");
        p.FechaInicial.ShouldBe(new DateOnly(2026, 11, 1));
        p.FechaFinal.ShouldBe(new DateOnly(2026, 11, 4));
        p.Flete.ShouldBe(1_500_000m);
        p.Anticipo.ShouldBe(500_000m);
        p.SaldoAnterior.ShouldBe(10_000m);
        p.TotalGastos.ShouldBe(1_045_000m);
        p.EstadoRevision.ShouldBe(EstadoRevision.Pendiente);
        p.CreadoPorUsuarioId.ShouldBeNull();
        p.Gastos.Select(g => g.Orden).ShouldBe([1, 2]);
        p.Gastos.ShouldAllBe(g => Domain.Services.ConceptoNormalizer.CategoriasCanonicas.Contains(g.ConceptoCanonico));
    }

    [Fact]
    public void PlanillaDesdeApp_FechasDelOcrInvertidas_SeCorrigen()
    {
        var ocr = new PlanillaOcrDataDto("X", "CALI", "PASTO", 2_000_000m, 300_000m, 0m, 0m, [],
            FechaInicial: new DateOnly(2026, 11, 10), FechaFinal: new DateOnly(2026, 11, 2));
        var p = PlanillaDesdeApp.Crear(ocr, ViajeDePrueba(), "JYP108", "C", 0m, 60, DateTime.UtcNow);
        p.FechaFinal.ShouldBe(p.FechaInicial);
        p.Origen.ShouldBe("CALI");
        p.Flete.ShouldBe(2_000_000m);
        p.Anticipo.ShouldBe(300_000m);
    }

    [Theory]
    [InlineData(null, 10, null)]
    [InlineData("   ", 10, null)]
    [InlineData("  abc ", 10, "abc")]
    [InlineData("abcdefghij", 4, "abcd")]
    public void Recortar(string? texto, int maximo, string? esperado) => PlanillaDesdeApp.Recortar(texto, maximo).ShouldBe(esperado);

    [Fact]
    public void NombresRepetidos_SinDistinguirMayusculas()
    {
        SincronizadorSharePoint.TieneNombresRepetidos([new("a.jpg"), new("b.jpg")]).ShouldBeFalse();
        SincronizadorSharePoint.TieneNombresRepetidos([new("a.jpg"), new("A.JPG")]).ShouldBeTrue();
        SincronizadorSharePoint.TieneNombresRepetidos([]).ShouldBeFalse();
    }

    // ------------------------------------------------------------------ errores

    [Theory]
    [InlineData(429, true)]
    [InlineData(503, true)]
    [InlineData(500, true)]
    [InlineData(408, true)]
    [InlineData(null, true)]   // red o tiempo agotado
    [InlineData(404, false)]
    [InlineData(403, false)]
    [InlineData(400, false)]
    public void EsTransitorio(int? codigo, bool esperado) =>
        SincronizadorSharePoint.EsTransitorio(new SitioViajesException("x", codigo)).ShouldBe(esperado);

    // ------------------------------------------------------------------ registro del worker

    private sealed class EntornoFalso(string nombre) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = nombre;
        public string ApplicationName { get; set; } = "LogisticaBackend";
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static IServiceCollection Registrar(string entorno, Dictionary<string, string?> config)
    {
        var servicios = new ServiceCollection();
        servicios.AddSitioViajes(new ConfigurationBuilder().AddInMemoryCollection(config).Build(), new EntornoFalso(entorno));
        return servicios;
    }

    private static bool TieneWorker(IServiceCollection s) => s.Any(d => d.ImplementationType == typeof(SincronizacionSharePointWorker));

    [Fact]
    public void Worker_SeRegistraConElFalso_YNoSiSeApagaPorConfiguracion()
    {
        TieneWorker(Registrar("Development", new())).ShouldBeTrue();
        TieneWorker(Registrar("Development", new() { ["SharePoint:Sincronizacion:Activa"] = "false" })).ShouldBeFalse();
    }

    [Fact]
    public void Worker_NoSeRegistraEnProductionDeshabilitado()
    {
        var servicios = Registrar("Production", new());
        TieneWorker(servicios).ShouldBeFalse();
        servicios.ShouldNotContain(d => d.ServiceType == typeof(SincronizadorSharePoint));
    }
}
