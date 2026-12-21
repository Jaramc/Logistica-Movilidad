using LogisticaBackend.Data;
using LogisticaBackend.DTOs;
using LogisticaBackend.Interfaces;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace LogisticaBackend.Tests.Integracion.Infraestructura;

/// <summary>
/// La API completa (Program real: Identity, CSRF, rate limiting, encabezados, auditoría…) contra
/// un PostgreSQL real. Solo se reemplaza el OCR de Azure por un doble controlable.
/// </summary>
public class FabricaApi : WebApplicationFactory<Program>
{
    private readonly string _cadenaConexion;
    private readonly Dictionary<string, string?> _ajustes;

    public OcrFalso Ocr { get; } = new();

    /// <summary>Todo lo que la app escribe en el log (para comprobar que no salen secretos).</summary>
    public RegistroLogs Logs { get; } = new();

    /// <summary>Azure de los soportes (bloque 6).</summary>
    public AzureSoportesFalso AzureSoportes { get; } = new();

    /// <summary>Desarmada por defecto; las pruebas de concurrencia la arman.</summary>
    public BarreraBloqueoConductor BarreraBloqueo { get; } = new();

    /// <summary>Cadena de conexión de la base de esta fábrica (para retener bloqueos desde otra conexión).</summary>
    public string CadenaConexion => _cadenaConexion;

    /// <summary>Modelo de Movi simulado (ver ModeloMoviGuionado).</summary>
    public ModeloMoviGuionado Movi { get; } = new();

    public FabricaApi(PostgresFixture postgres, string baseDeDatos, Dictionary<string, string?>? ajustes = null)
    {
        _cadenaConexion = postgres.CadenaConexion(baseDeDatos);
        _ajustes = new Dictionary<string, string?>
        {
            ["BaseDatos:AplicarMigraciones"] = "true",
            // Revalidar la sesión en cada petición: así se prueba que desactivar cierra sesiones.
            ["Seguridad:IntervaloValidacionSesion"] = "00:00:00",
            // Límites altos por defecto; la prueba de rate limiting usa su propia fábrica.
            ["LimitePeticiones:LoginPorIp"] = "10000",
            ["LimitePeticiones:LoginPorUsuario"] = "10000",
            ["LimitePeticiones:OcrPorUsuario"] = "10000",
            ["LimitePeticiones:FotoPorUsuario"] = "10000",
            ["LimitePeticiones:CuentaPorUsuario"] = "10000",
            ["LimitePeticiones:ExportacionPorUsuario"] = "10000",
            ["LimitePeticiones:MoviPorUsuario"] = "10000",
            ["LimitePeticiones:CargaSoportesPorUsuario"] = "10000",
            ["LimitePeticiones:LoginConductorPorIp"] = "10000",
            ["LimitePeticiones:ViajesConductorPorHora"] = "10000",
            ["LimitePeticiones:SoportesConductorPorHora"] = "10000",
            ["LimitePeticiones:ReportesConductorPorHora"] = "10000",
            ["Movi:CupoDiarioPorUsuario"] = "0",
            ["Movi:CupoDiarioTotal"] = "0",
            ["LimitePeticiones:GlobalPorCliente"] = "100000",
            // Almacén de fotos en una carpeta temporal propia de cada fábrica.
            // El worker de SharePoint no corre solo: las pruebas ejecutan el ciclo a mano sobre el falso.
            ["SharePoint:Sincronizacion:Activa"] = "false",
            ["Empresa:Nit"] = "900123456",
            ["Alertas:TareaDiariaActiva"] = "false",
            ["Lectura:WorkerActivo"] = "false",
            ["Expediente:ReintentosActivos"] = "false",
            ["Almacen:Ruta"] = Path.Combine(Path.GetTempPath(), "lm-almacen-pruebas", Guid.NewGuid().ToString("N")),
        };
        foreach (var (clave, valor) in ajustes ?? new())
        {
            _ajustes[clave] = valor;
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Pruebas"); // ni Development (Swagger) ni Production (exige secretos reales)
        builder.UseSetting("ConnectionStrings:DefaultConnection", _cadenaConexion);
        foreach (var (clave, valor) in _ajustes)
        {
            builder.UseSetting(clave, valor);
        }

        builder.ConfigureTestServices(servicios =>
        {
            servicios.RemoveAll<IPlanillaOcrService>();
            servicios.AddSingleton<IPlanillaOcrService>(Ocr);
            servicios.RemoveAll<LogisticaBackend.Services.LecturaSoportes.ILectorDocumentosAzure>();
            servicios.AddSingleton<LogisticaBackend.Services.LecturaSoportes.ILectorDocumentosAzure>(AzureSoportes);
            servicios.ConfigureDbContext<AppDbContext>(o => o.AddInterceptors(BarreraBloqueo));
            servicios.AddSingleton<Microsoft.Extensions.Logging.ILoggerProvider>(Logs);
            // Movi: nunca Claude ni Gemini en las pruebas. Cada prueba fija el guion del modelo.
            servicios.RemoveAll<LogisticaBackend.Services.Movi.IModeloMovi>();
            servicios.AddSingleton<LogisticaBackend.Services.Movi.IModeloMovi>(Movi);
        });
    }
}

/// <summary>Doble del OCR: no llama a Azure. Puede forzarse a lanzar una excepción.</summary>
public sealed class OcrFalso : IPlanillaOcrService
{
    public Exception? ExcepcionAForzar { get; set; }

    /// <summary>Fechas que "lee" el OCR (por defecto ninguna). Quien las cambia las devuelve a null al terminar.</summary>
    public (DateOnly Inicial, DateOnly Final)? Fechas { get; set; }

    public Task<PlanillaOcrResponseDto> ProcesarPlanillaAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        if (ExcepcionAForzar is not null) throw ExcepcionAForzar;
        return Task.FromResult(new PlanillaOcrResponseDto("Procesado",
            new PlanillaOcrDataDto("HCN640", "BOGOTA", "MEDELLIN", 0m, 2_800_000m, 0m, 0m,
                new List<GastoDetalleOcrDto> { new("Peaje Pescadero", 45_000m, 0.9f), new("ACPM", 1_158_300m, 0.8f) },
                ConfianzaPromedio: 0.85f,
                CamposNoEncontrados: new List<string> { "Flete" },
                JsonOcrCrudo: JsonOcrCrudoFalso,
                FechaInicial: Fechas?.Inicial, FechaFinal: Fechas?.Final)));
    }

    public const string JsonOcrCrudoFalso =
        """[{"nombre":"Placa","content":"HCN640","confidence":0.9},{"nombre":"Anticipo","content":"$ 2.800.000","confidence":0.8}]""";
}

/// <summary>Guarda los mensajes del log ya formateados, de cualquier nivel.</summary>
public sealed class RegistroLogs : Microsoft.Extensions.Logging.ILoggerProvider
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _mensajes = new();

    public IReadOnlyCollection<string> Mensajes => _mensajes;

    public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoria) => new Registrador(this, categoria);

    public void Dispose() { }

    private sealed class Registrador(RegistroLogs registro, string categoria) : Microsoft.Extensions.Logging.ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel nivel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel nivel, Microsoft.Extensions.Logging.EventId id, TState estado,
            Exception? excepcion, Func<TState, Exception?, string> formato)
        {
            registro._mensajes.Enqueue($"{categoria}: {formato(estado, excepcion)} {excepcion}");
        }
    }
}
