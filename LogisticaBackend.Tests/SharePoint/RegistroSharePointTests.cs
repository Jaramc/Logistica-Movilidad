using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using LogisticaBackend.SharePoint;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Shouldly;

namespace LogisticaBackend.Tests.SharePoint;

/// <summary>Bloque 4 de la fase 2: opciones validadas al arrancar y registro según SharePoint:Habilitado.</summary>
public sealed class RegistroSharePointTests : IDisposable
{
    private readonly string _carpeta = Path.Combine(Path.GetTempPath(), "lm-sp-registro", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_carpeta)) Directory.Delete(_carpeta, recursive: true);
    }

    private string CertificadoDePrueba()
    {
        Directory.CreateDirectory(_carpeta);
        using var rsa = RSA.Create(2048);
        var solicitud = new CertificateRequest("CN=Prueba Logistica", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = solicitud.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var ruta = Path.Combine(_carpeta, "prueba.pfx");
        File.WriteAllBytes(ruta, cert.Export(X509ContentType.Pfx));
        return ruta;
    }

    private Dictionary<string, string?> ConfigCompleta() => new()
    {
        ["SharePoint:Habilitado"] = "true",
        ["SharePoint:TenantId"] = Guid.NewGuid().ToString(),
        ["SharePoint:ClientId"] = Guid.NewGuid().ToString(),
        ["SharePoint:CertificadoRuta"] = CertificadoDePrueba(),
        ["SharePoint:SitioId"] = $"contoso.sharepoint.com,{Guid.NewGuid()},{Guid.NewGuid()}",
        ["SharePoint:SitioUrl"] = "https://contoso.sharepoint.com/sites/Viajes",
        ["SharePoint:Listas:Placas"] = Guid.NewGuid().ToString(),
        ["SharePoint:Listas:Viajes"] = Guid.NewGuid().ToString(),
        ["SharePoint:Listas:Soportes"] = Guid.NewGuid().ToString(),
        ["SharePoint:Listas:Perfiles"] = Guid.NewGuid().ToString(),
        ["SharePoint:Listas:Reportes"] = Guid.NewGuid().ToString(),
    };

    private static ServiceProvider Proveedor(Dictionary<string, string?> config, string entorno = "Development")
    {
        var configuracion = new ConfigurationBuilder().AddInMemoryCollection(config).Build();
        var servicios = new ServiceCollection();
        servicios.AddLogging();
        servicios.AddSitioViajes(configuracion, new EntornoFalso(entorno));
        return servicios.BuildServiceProvider();
    }

    private sealed class EntornoFalso(string nombre) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = nombre;
        public string ApplicationName { get; set; } = "LogisticaBackend";
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    public async Task Production_Deshabilitado_NuncaResuelveElFalsoYNoHaceNada(string? habilitado)
    {
        var config = new Dictionary<string, string?>();
        if (habilitado is not null) config["SharePoint:Habilitado"] = habilitado;
        using var sp = Proveedor(config, "Production");

        var sitio = sp.GetRequiredService<ISitioViajes>();
        sitio.ShouldBeOfType<SitioViajesDeshabilitado>();
        sitio.ShouldNotBeOfType<SitioViajesFalso>();
        sp.GetService<SitioViajesFalso>().ShouldBeNull();
        sp.GetService<IHttpClientFactory>().ShouldBeNull();

        var estado = sp.GetRequiredService<EstadoIntegracionSharePoint>();
        estado.Modo.ShouldBe(ModoSharePoint.Deshabilitado);
        estado.SincronizacionActiva.ShouldBeFalse();
        sp.GetServices<IHostedService>().ShouldContain(h => h is AvisoSharePointDeshabilitado);

        // No hace nada: lecturas vacías, escrituras descartadas.
        (await sitio.LeerCambiosAsync(ListaSitio.Viajes, null)).Elementos.ShouldBeEmpty();
        (await sitio.ListarPlacasAsync()).ShouldBeEmpty();
        await sitio.ActualizarCamposAsync(ListaSitio.Viajes, 1, new Dictionary<string, object?> { ["X"] = 1 });
    }

    [Fact]
    public async Task Production_Deshabilitado_EscribeLaAdvertenciaAlArrancar()
    {
        var registro = new RegistroLogFalso();
        var aviso = new AvisoSharePointDeshabilitado(registro);
        await aviso.StartAsync(CancellationToken.None);
        registro.Mensajes.ShouldHaveSingleItem().ShouldStartWith("Warning: Sincronización con SharePoint deshabilitada");
    }

    [Fact]
    public void Production_Habilitado_UsaElClienteReal()
    {
        using var sp = Proveedor(ConfigCompleta(), "Production");
        sp.GetRequiredService<ISitioViajes>().ShouldBeOfType<SitioViajesGraph>();
        sp.GetRequiredService<EstadoIntegracionSharePoint>().Modo.ShouldBe(ModoSharePoint.Real);
        sp.GetService<SitioViajesFalso>().ShouldBeNull();
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Pruebas")]
    public void FueraDeProduction_Deshabilitado_UsaElFalso(string entorno)
    {
        using var sp = Proveedor(new(), entorno);
        sp.GetRequiredService<ISitioViajes>().ShouldBeOfType<SitioViajesFalso>();
        sp.GetRequiredService<EstadoIntegracionSharePoint>().Modo.ShouldBe(ModoSharePoint.Falso);
        // Se miran los descriptores: resolver los IHostedService exigiría todo Program (TimeProvider…).
        var servicios = new ServiceCollection();
        servicios.AddSitioViajes(new ConfigurationBuilder().Build(), new EntornoFalso(entorno));
        servicios.ShouldNotContain(d => d.ImplementationType == typeof(AvisoSharePointDeshabilitado));
    }

    private sealed class RegistroLogFalso : Microsoft.Extensions.Logging.ILogger<AvisoSharePointDeshabilitado>
    {
        public List<string> Mensajes { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter) => Mensajes.Add($"{logLevel}: {formatter(state, exception)}");
    }

    [Fact]
    public void Deshabilitado_PorDefecto_RegistraElFalsoComoUnico()
    {
        using var sp = Proveedor(new());
        var sitio = sp.GetRequiredService<ISitioViajes>();
        sitio.ShouldBeOfType<SitioViajesFalso>();
        sp.GetRequiredService<ISitioViajes>().ShouldBeSameAs(sitio); // conserva su estado
        sp.GetRequiredService<IOptions<SharePointOptions>>().Value.Habilitado.ShouldBeFalse();
        sp.GetService<IHttpClientFactory>().ShouldBeNull(); // no hay clientes hacia Microsoft
    }

    [Fact]
    public void Habilitado_ConConfiguracionCompleta_ArmaElClienteRealSinLlamarANada()
    {
        using var sp = Proveedor(ConfigCompleta());
        sp.GetRequiredService<ISitioViajes>().ShouldBeOfType<SitioViajesGraph>();
        sp.GetRequiredService<IHttpClientFactory>().CreateClient(RegistroSharePoint.ClienteRest).BaseAddress
            .ShouldBe(new Uri("https://contoso.sharepoint.com/sites/Viajes/"));
    }

    [Fact]
    public void Habilitado_SinDatos_FallaConTodosLosErrores()
    {
        using var sp = Proveedor(new() { ["SharePoint:Habilitado"] = "true" });
        var ex = Should.Throw<OptionsValidationException>(() => sp.GetRequiredService<IOptions<SharePointOptions>>().Value);
        var mensaje = string.Join(" | ", ex.Failures);
        mensaje.ShouldContain("TenantId");
        mensaje.ShouldContain("ClientId");
        mensaje.ShouldContain("CertificadoRuta o CertificadoHuella");
        mensaje.ShouldContain("SitioId");
        mensaje.ShouldContain("SitioUrl");
        mensaje.ShouldContain("Listas:Soportes");
    }

    [Theory]
    [InlineData("SharePoint:SitioUrl", "http://contoso.sharepoint.com/sites/Viajes", "SitioUrl")]
    [InlineData("SharePoint:SitioId", "contoso.sharepoint.com", "SitioId")]
    [InlineData("SharePoint:Listas:Viajes", "Viajes", "Listas:Viajes")]
    [InlineData("SharePoint:CertificadoRuta", "/no/existe.pfx", "CertificadoRuta no existe")]
    [InlineData("SharePoint:Resiliencia:MaxReintentos", "-1", "Resiliencia")]
    public void Habilitado_ValorInvalido_Falla(string clave, string valor, string esperado)
    {
        var config = ConfigCompleta();
        config[clave] = valor;
        using var sp = Proveedor(config);
        var ex = Should.Throw<OptionsValidationException>(() => sp.GetRequiredService<IOptions<SharePointOptions>>().Value);
        string.Join(" | ", ex.Failures).ShouldContain(esperado);
    }

    [Fact]
    public void Habilitado_ConRutaYHuella_UsaElPfxSiLaHuellaCoincide()
    {
        // El script 2 imprime las dos: pegar ambas no debe impedir el arranque.
        var config = ConfigCompleta();
        using (var cert = X509CertificateLoader.LoadPkcs12FromFile(config["SharePoint:CertificadoRuta"]!, null))
        {
            config["SharePoint:CertificadoHuella"] = cert.Thumbprint.ToLowerInvariant();
        }
        using var sp = Proveedor(config);
        sp.GetRequiredService<ISitioViajes>().ShouldBeOfType<SitioViajesGraph>();
    }

    [Fact]
    public void Habilitado_ConHuellaQueNoEsLaDelPfx_Falla()
    {
        var config = ConfigCompleta();
        config["SharePoint:CertificadoHuella"] = new string('A', 40);
        using var sp = Proveedor(config);
        var opciones = sp.GetRequiredService<IOptions<SharePointOptions>>().Value; // el formato es válido
        Should.Throw<InvalidOperationException>(() => RegistroSharePoint.CargarCertificado(opciones)).Message.ShouldContain("no coincide");
    }

    [Fact]
    public void Aplicacion_EnPruebas_UsaElFalso()
    {
        // La fábrica de integración no define SharePoint: el valor por defecto debe ser el falso.
        new SharePointOptions().Habilitado.ShouldBeFalse();
    }
}
