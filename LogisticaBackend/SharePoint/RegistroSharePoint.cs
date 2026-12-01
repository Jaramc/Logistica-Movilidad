using System.Security.Cryptography.X509Certificates;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Options;
using Microsoft.Graph;

namespace LogisticaBackend.SharePoint;

/// <summary>Credencial de la app del backend (certificado), compartida por Graph y la REST.</summary>
public sealed record CredencialSharePoint(TokenCredential Credencial);

public static class RegistroSharePoint
{
    public const string ClienteGraph = "SharePoint.Graph";
    public const string ClienteRest = "SharePoint.Rest";
    private static readonly string[] AlcanceGraph = ["https://graph.microsoft.com/.default"];

    /// <summary>
    /// Registra <see cref="ISitioViajes"/> y <see cref="EstadoIntegracionSharePoint"/>:
    /// - Habilitado = true: cliente real (Graph + REST).
    /// - Habilitado = false fuera de Production: falso en memoria; nada habla con Microsoft.
    /// - Habilitado = false en Production: implementación que no hace nada, advertencia en el log
    ///   al arrancar y el worker no se inicia. El falso nunca se registra en Production.
    /// </summary>
    public static IServiceCollection AddSitioViajes(this IServiceCollection servicios, IConfiguration configuracion, IHostEnvironment entorno)
    {
        var seccion = configuracion.GetSection(SharePointOptions.SectionName);
        servicios.AddSingleton<IValidateOptions<SharePointOptions>, ValidadorSharePointOptions>();
        servicios.AddOptions<SharePointOptions>().Bind(seccion).ValidateOnStart();

        var habilitado = seccion.GetValue<bool>(nameof(SharePointOptions.Habilitado));
        if (!habilitado && entorno.IsProduction())
        {
            servicios.AddSingleton(new EstadoIntegracionSharePoint(ModoSharePoint.Deshabilitado));
            servicios.AddSingleton<ISitioViajes, SitioViajesDeshabilitado>();
            servicios.AddHostedService<AvisoSharePointDeshabilitado>();
            return servicios;
        }

        if (!habilitado)
        {
            servicios.AddSingleton(new EstadoIntegracionSharePoint(ModoSharePoint.Falso));
            servicios.AddSingleton<SitioViajesFalso>();
            servicios.AddSingleton<ISitioViajes>(sp => sp.GetRequiredService<SitioViajesFalso>());
            AgregarSincronizacion(servicios, seccion);
            return servicios;
        }

        servicios.AddSingleton(new EstadoIntegracionSharePoint(ModoSharePoint.Real));
        servicios.AddSingleton(sp => new CredencialSharePoint(CrearCredencial(Opciones(sp))));

        // Resiliencia por fuera y token por dentro: cada reintento pide (o reutiliza) un token vigente.
        servicios.AddHttpClient(ClienteGraph)
            .AddResilienceHandler("sharepoint-graph", (b, ctx) => ResilienciaSharePoint.Configurar(b, Opciones(ctx.ServiceProvider).Resiliencia));

        var rest = servicios.AddHttpClient(ClienteRest, (sp, cliente) =>
            {
                cliente.BaseAddress = new Uri(Opciones(sp).SitioUrl!.TrimEnd('/') + "/");
                cliente.DefaultRequestHeaders.Accept.ParseAdd("application/json;odata=nometadata");
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        rest.AddResilienceHandler("sharepoint-rest", (b, ctx) => ResilienciaSharePoint.Configurar(b, Opciones(ctx.ServiceProvider).Resiliencia));
        rest.AddHttpMessageHandler(sp => new TokenSharePointHandler(
                sp.GetRequiredService<CredencialSharePoint>().Credencial,
                new Uri(Opciones(sp).SitioUrl!).GetLeftPart(UriPartial.Authority)));

        servicios.AddTransient<ISitioViajes>(sp =>
        {
            var fabrica = sp.GetRequiredService<IHttpClientFactory>();
            var credencial = sp.GetRequiredService<CredencialSharePoint>().Credencial;
            var graph = new GraphServiceClient(fabrica.CreateClient(ClienteGraph), credencial, AlcanceGraph);
            return new SitioViajesGraph(graph, fabrica.CreateClient(ClienteRest), Opciones(sp));
        });
        AgregarSincronizacion(servicios, seccion);
        return servicios;
    }

    /// <summary>Ingesta (y, en el bloque 7, publicación). El worker no se inicia si Sincronizacion:Activa = false.</summary>
    private static void AgregarSincronizacion(IServiceCollection servicios, IConfigurationSection seccion)
    {
        servicios.AddScoped<Sincronizacion.SincronizadorSharePoint>();
        servicios.AddScoped<Sincronizacion.PublicadorSharePoint>();
        if (seccion.GetValue("Sincronizacion:Activa", true))
        {
            servicios.AddHostedService<Sincronizacion.SincronizacionSharePointWorker>();
        }
    }

    private static SharePointOptions Opciones(IServiceProvider sp) => sp.GetRequiredService<IOptions<SharePointOptions>>().Value;

    internal static ClientCertificateCredential CrearCredencial(SharePointOptions o) =>
        new(o.TenantId, o.ClientId, CargarCertificado(o));

    /// <summary>Carga el .pfx (comprobando la huella si también se configuró) o lo busca por huella.</summary>
    public static X509Certificate2 CargarCertificado(SharePointOptions o)
    {
        if (string.IsNullOrWhiteSpace(o.CertificadoRuta)) return BuscarPorHuella(o.CertificadoHuella!);

        var certificado = X509CertificateLoader.LoadPkcs12FromFile(o.CertificadoRuta, o.CertificadoClave);
        if (!string.IsNullOrWhiteSpace(o.CertificadoHuella)
            && !string.Equals(certificado.Thumbprint, o.CertificadoHuella, StringComparison.OrdinalIgnoreCase))
        {
            certificado.Dispose();
            throw new InvalidOperationException("La huella de SharePoint:CertificadoRuta no coincide con SharePoint:CertificadoHuella.");
        }
        return certificado;
    }

    private static X509Certificate2 BuscarPorHuella(string huella)
    {
        foreach (var ubicacion in new[] { StoreLocation.CurrentUser, StoreLocation.LocalMachine })
        {
            using var almacen = new X509Store(StoreName.My, ubicacion);
            almacen.Open(OpenFlags.ReadOnly);
            var encontrados = almacen.Certificates.Find(X509FindType.FindByThumbprint, huella, validOnly: false);
            if (encontrados.Count > 0) return encontrados[0];
        }
        throw new InvalidOperationException("No se encontró el certificado de SharePoint por su huella en el almacén My.");
    }
}
