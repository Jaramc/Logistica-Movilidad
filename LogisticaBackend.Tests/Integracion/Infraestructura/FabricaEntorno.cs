using LogisticaBackend.E2E;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace LogisticaBackend.Tests.Integracion.Infraestructura;

/// <summary>
/// La API real en el entorno que diga la prueba (E2E, Production…), sin reemplazar ningún servicio:
/// a diferencia de <see cref="FabricaApi"/>, aquí se prueba justamente lo que registra cada entorno.
/// </summary>
public sealed class FabricaEntorno : WebApplicationFactory<Program>
{
    /// <summary>Secreto del controlador de soporte para todas las pruebas (la variable de entorno es del proceso).</summary>
    public static readonly string SecretoE2E = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

    private readonly string _entorno;
    private readonly Dictionary<string, string?> _ajustes;

    static FabricaEntorno() => Environment.SetEnvironmentVariable(EntornoE2E.VariableSecreto, SecretoE2E);

    public FabricaEntorno(string entorno, Dictionary<string, string?> ajustes)
    {
        _entorno = entorno;
        _ajustes = ajustes;
    }

    /// <summary>Entorno E2E aislado como lo levanta e2e/levantar.sh, sobre una base <c>*_e2e</c> propia.</summary>
    public static FabricaEntorno E2E(PostgresFixture postgres, string baseDeDatos = "pruebas_e2e") => new(EntornoE2E.Nombre, new()
    {
        ["ConnectionStrings:DefaultConnection"] = postgres.CadenaConexion(baseDeDatos),
        ["Almacen:Ruta"] = Path.Combine(Path.GetTempPath(), "lm-almacen-pruebas", "e2e-" + Guid.NewGuid().ToString("N")),
        ["E2E:RutaFixtures"] = Path.Combine(AppContext.BaseDirectory, "Fixtures"),
    });

    /// <summary>Production con configuración completa (ficticia): arranca y sirve la API.</summary>
    public static FabricaEntorno Production(PostgresFixture postgres) => new("Production", new()
    {
        ["ConnectionStrings:DefaultConnection"] = postgres.CadenaConexion("produccion_simulada"),
        ["BaseDatos:AplicarMigraciones"] = "true",
        ["AzureDocumentIntelligence:Endpoint"] = "https://azure-ficticio.invalid/",
        ["AzureDocumentIntelligence:ApiKey"] = "clave-ficticia-de-produccion",
        ["Empresa:Nit"] = "900123456",
        ["Seguridad:RutaClavesDataProtection"] = Path.Combine(Path.GetTempPath(), "lm-dp-pruebas", Guid.NewGuid().ToString("N")),
        ["Almacen:Ruta"] = Path.Combine(Path.GetTempPath(), "lm-almacen-pruebas", Guid.NewGuid().ToString("N")),
        ["Expediente:ReintentosActivos"] = "false",
        ["Alertas:TareaDiariaActiva"] = "false",
        ["Lectura:WorkerActivo"] = "false",
    });

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(_entorno);
        foreach (var (clave, valor) in _ajustes)
        {
            builder.UseSetting(clave, valor);
        }
    }

    public HttpClient ClienteE2E(string? secreto = null)
    {
        var cliente = CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        if (secreto is not null) cliente.DefaultRequestHeaders.Add(EntornoE2E.EncabezadoSecreto, secreto);
        return cliente;
    }
}
