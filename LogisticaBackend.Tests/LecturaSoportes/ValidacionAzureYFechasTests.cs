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

}
