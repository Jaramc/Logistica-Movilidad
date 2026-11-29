using LogisticaBackend.Configuration;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Services.LecturaSoportes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Shouldly;

namespace LogisticaBackend.Tests.LecturaSoportes;

/// <summary>Bloque 6 de la fase 2: Azure obligatorio en Production y fecha de la factura frente al viaje.</summary>
public class ValidacionAzureYFechasTests
{
    private sealed class EntornoFalso(string nombre) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = nombre;
        public string ApplicationName { get; set; } = "LogisticaBackend";
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    /// <summary>Ejecuta la validación de arranque (ValidateOnStart) tal como la registra Program.</summary>
    private static void Arrancar(string entorno, Dictionary<string, string?> config)
    {
        var servicios = new ServiceCollection();
        servicios.AddSingleton<IHostEnvironment>(new EntornoFalso(entorno));
        servicios.AddOpcionesAzureOcr(new ConfigurationBuilder().AddInMemoryCollection(config).Build());
        using var sp = servicios.BuildServiceProvider();
        sp.GetRequiredService<IStartupValidator>().Validate();
    }

    private static readonly Dictionary<string, string?> AzureValido = new()
    {
        ["AzureDocumentIntelligence:Endpoint"] = "https://recurso-prueba.cognitiveservices.azure.com/",
        ["AzureDocumentIntelligence:ApiKey"] = "clave-de-prueba-0123456789",
    };

    [Fact]
    public void Production_SinAzure_NoArranca()
    {
        var ex = Should.Throw<OptionsValidationException>(() => Arrancar("Production", new()));
        ex.Message.ShouldContain("Azure Document Intelligence");
    }

    [Fact]
    public void Production_ConAzureDeEjemplo_NoArranca() =>
        Should.Throw<OptionsValidationException>(() => Arrancar("Production", new()
        {
            ["AzureDocumentIntelligence:Endpoint"] = "https://<tu-recurso>.cognitiveservices.azure.com/",
            ["AzureDocumentIntelligence:ApiKey"] = "<tu-api-key>",
        }));

    [Fact]
    public void Production_ConAzure_Arranca() => Should.NotThrow(() => Arrancar("Production", AzureValido));

    [Theory]
    [InlineData("Development")]
    [InlineData("Pruebas")]
    public void FueraDeProduction_SinAzure_Arranca(string entorno) => Should.NotThrow(() => Arrancar(entorno, new()));

    // ------------------------------------------------------------------ fecha de la factura

    private static Viaje Viaje(string inicio, string? fin) => new()
    {
        FechaInicio = DateOnly.Parse(inicio), FechaFin = fin is null ? null : DateOnly.Parse(fin),
    };

    [Theory]
    [InlineData("2026-11-01", "2026-11-04", "2026-11-01", false)]
    [InlineData("2026-11-01", "2026-11-04", "2026-10-31", false)] // un día antes: tolerancia
    [InlineData("2026-11-01", "2026-11-04", "2026-10-30", true)]
    [InlineData("2026-11-01", "2026-11-04", "2026-11-05", false)] // un día después: tolerancia
    [InlineData("2026-11-01", "2026-11-04", "2026-11-06", true)]
    [InlineData("2026-11-01", null, "2026-11-29", false)]         // abierto: hasta hoy
    [InlineData("2026-11-01", null, "2026-11-30", false)]         // mañana: tolerancia
    [InlineData("2026-11-01", null, "2026-12-01", true)]
    public void FechaFueraDelViaje(string inicio, string? fin, string fecha, bool fuera)
    {
        var detalle = LectorSoportes.FechaFueraDelViaje(DateOnly.Parse(fecha), Viaje(inicio, fin), new DateOnly(2026, 11, 29));
        (detalle is not null).ShouldBe(fuera);
    }

    [Fact]
    public void FechaFueraDelViaje_DetalleConFechasColombianas() =>
        LectorSoportes.FechaFueraDelViaje(new DateOnly(2026, 11, 10), Viaje("2026-11-01", "2026-11-04"), new DateOnly(2026, 11, 29))
            .ShouldBe("La factura es del 10/11/2026 y el viaje va del 01/11/2026 a 04/11/2026.");
}
