using System.Text.RegularExpressions;
using Azure.AI.FormRecognizer.DocumentAnalysis;
using LogisticaBackend.Configuration;
using LogisticaBackend.SharePoint;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace LogisticaBackend.E2E;

/// <summary>Opciones del entorno E2E. El secreto no se lee de la configuración, solo de la variable de entorno.</summary>
public sealed class OpcionesE2E
{
    public string Secreto { get; set; } = string.Empty;

    /// <summary>Carpeta con los fixtures de Azure (LogisticaBackend.Tests/Fixtures).</summary>
    public string RutaFixtures { get; set; } = string.Empty;
}

/// <summary>Reloj del entorno E2E: la hora real más un desfase que las pruebas mueven (A13 a los 31 días).</summary>
public sealed class RelojE2E : TimeProvider
{
    private long _desfaseTicks;

    public TimeSpan Desfase
    {
        get => TimeSpan.FromTicks(Interlocked.Read(ref _desfaseTicks));
        set => Interlocked.Exchange(ref _desfaseTicks, value.Ticks);
    }

    public override DateTimeOffset GetUtcNow() => System.GetUtcNow() + Desfase;
}

/// <summary>
/// Entorno de pruebas de punta a punta (ASPNETCORE_ENVIRONMENT=E2E, exactamente). Solo en él:
/// - existe el controlador de soporte /api/_e2e (en cualquier otro entorno ni siquiera se descubre);
/// - Azure Document Intelligence se reemplaza por <see cref="AzureFalsoE2E"/>;
/// - el reloj de toda la app es <see cref="RelojE2E"/>.
/// Al arrancar, <see cref="VerificarArranque"/> se niega a seguir si el controlador aparece fuera de
/// E2E o si el entorno E2E no está aislado (secreto, base local *_e2e, SharePoint falso, almacén e2e).
/// </summary>
public static partial class EntornoE2E
{
    public const string Nombre = "E2E";
    public const string VariableSecreto = "LOGISTICA_E2E_SECRETO";
    public const string EncabezadoSecreto = "X-E2E-Secreto";
    public const int LongitudMinimaSecreto = 32;

    private static readonly string[] HostsLocales = ["localhost", "127.0.0.1", "::1", "[::1]"];

    /// <summary>Comparación exacta: "e2e", "E2E " o "Production" no cuentan.</summary>
    public static bool Es(IHostEnvironment entorno) => string.Equals(entorno.EnvironmentName, Nombre, StringComparison.Ordinal);

    public static bool EsControladorE2E(Type tipo) =>
        tipo.Namespace is { } ns && ns.StartsWith(typeof(EntornoE2E).Namespace!, StringComparison.Ordinal);

    [GeneratedRegex("^[a-z0-9_]+_e2e$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex NombreBaseE2E();

    /// <summary>Fuera de E2E, los controladores de este espacio de nombres no se descubren.</summary>
    public static IMvcBuilder ConControladoresSegunEntorno(this IMvcBuilder mvc, IHostEnvironment entorno) =>
        mvc.ConfigureApplicationPartManager(partes =>
        {
            foreach (var proveedor in partes.FeatureProviders.OfType<ControllerFeatureProvider>().ToList())
            {
                partes.FeatureProviders.Remove(proveedor);
            }
            partes.FeatureProviders.Add(new ProveedorControladores(Es(entorno)));
        });

    private sealed class ProveedorControladores(bool incluirE2E) : ControllerFeatureProvider
    {
        protected override bool IsController(System.Reflection.TypeInfo typeInfo) =>
            base.IsController(typeInfo) && (incluirE2E || !EsControladorE2E(typeInfo));
    }

    /// <summary>Registra los falsos del entorno E2E. Fuera de E2E no hace nada.</summary>
    public static IServiceCollection AddEntornoE2E(this IServiceCollection servicios, IConfiguration configuracion, IHostEnvironment entorno)
    {
        if (!Es(entorno)) return servicios;

        var secreto = Environment.GetEnvironmentVariable(VariableSecreto) ?? string.Empty;
        var rutaFixtures = configuracion["E2E:RutaFixtures"];
        servicios.Configure<OpcionesE2E>(o =>
        {
            o.Secreto = secreto;
            o.RutaFixtures = Path.GetFullPath(string.IsNullOrWhiteSpace(rutaFixtures)
                ? Path.Combine(entorno.ContentRootPath, "..", "LogisticaBackend.Tests", "Fixtures")
                : rutaFixtures);
        });

        servicios.AddSingleton<CatalogoArchivosE2E>();
        servicios.AddScoped<FiltroSecretoE2E>();

        // Azure: nunca el real. Endpoint y clave ficticios para que los servicios lo den por disponible.
        servicios.PostConfigure<AzureOcrOptions>(o =>
        {
            o.Endpoint = "https://azure-falso.e2e.invalid/";
            o.ApiKey = "e2e-falso";
        });
        servicios.Replace(ServiceDescriptor.Singleton<DocumentAnalysisClient>(sp => new AzureFalsoE2E(sp.GetRequiredService<CatalogoArchivosE2E>())));

        // Movi: nunca Claude ni Gemini. Un modelo fijo que responde siempre igual a los mensajes de las pruebas.
        servicios.Replace(ServiceDescriptor.Singleton<Services.Movi.IModeloMovi, ModeloMoviE2E>());

        var reloj = new RelojE2E();
        servicios.AddSingleton(reloj);
        servicios.Replace(ServiceDescriptor.Singleton<TimeProvider>(reloj));
        return servicios;
    }

    /// <summary>Se llama justo después de construir la app, antes de tocar la base de datos.</summary>
    public static void VerificarArranque(WebApplication app) =>
        VerificarArranque(app.Services.GetRequiredService<ApplicationPartManager>(), app.Environment, app.Configuration, app.Services);

    public static void VerificarArranque(ApplicationPartManager partes, IHostEnvironment entorno, IConfiguration configuracion, IServiceProvider? servicios = null)
    {
        var controladores = new ControllerFeature();
        partes.PopulateFeature(controladores);
        var hayControladorE2E = controladores.Controllers.Any(EsControladorE2E);

        if (!Es(entorno))
        {
            if (hayControladorE2E)
            {
                throw new InvalidOperationException(
                    $"El controlador de soporte E2E está activo en el entorno '{entorno.EnvironmentName}'. Solo puede existir en '{Nombre}'.");
            }
            return;
        }

        var secreto = Environment.GetEnvironmentVariable(VariableSecreto);
        if (string.IsNullOrWhiteSpace(secreto) || secreto.Trim().Length < LongitudMinimaSecreto)
        {
            throw new InvalidOperationException($"E2E: defina {VariableSecreto} con al menos {LongitudMinimaSecreto} caracteres.");
        }

        var cadena = new NpgsqlConnectionStringBuilder(ValidadorConfiguracion.ObtenerCadenaConexion(configuracion, entorno));
        if (cadena.Database is null || !NombreBaseE2E().IsMatch(cadena.Database))
        {
            throw new InvalidOperationException("E2E: la base de datos debe llamarse <nombre>_e2e (se borra al reiniciar).");
        }
        if (cadena.Host is null || !cadena.Host.Split(',').All(h => HostsLocales.Contains(h.Trim(), StringComparer.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("E2E: la base de datos debe estar en este equipo (localhost).");
        }

        if (configuracion.GetValue<bool>($"{SharePointOptions.SectionName}:{nameof(SharePointOptions.Habilitado)}"))
        {
            throw new InvalidOperationException("E2E: SharePoint:Habilitado debe ser false (se usa el falso en memoria).");
        }

        var almacen = configuracion[$"{AlmacenOptions.SectionName}:Ruta"];
        if (string.IsNullOrWhiteSpace(almacen) || !Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(almacen)))
                .Contains("e2e", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("E2E: defina Almacen:Ruta con una carpeta cuyo nombre contenga 'e2e' (se vacía al reiniciar).");
        }

        if (servicios is not null)
        {
            if (servicios.GetRequiredService<TimeProvider>() is not RelojE2E || servicios.GetRequiredService<ISitioViajes>() is not SitioViajesFalso
                || servicios.GetRequiredService<DocumentAnalysisClient>() is not AzureFalsoE2E)
            {
                throw new InvalidOperationException("E2E: el reloj, SharePoint y Azure deben ser los falsos del entorno E2E.");
            }
            servicios.GetRequiredService<CatalogoArchivosE2E>().VerificarFixtures();
            _ = servicios.GetRequiredService<IOptions<OpcionesE2E>>().Value;
        }
    }
}
