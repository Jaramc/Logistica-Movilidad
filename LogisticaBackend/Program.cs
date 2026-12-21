using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Http.Features;
using Azure;
using Azure.AI.FormRecognizer.DocumentAnalysis;
using FluentValidation;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using LogisticaBackend.Auth;
using LogisticaBackend.Configuration;
using LogisticaBackend.Data;
using LogisticaBackend.E2E;
using LogisticaBackend.Interfaces;
using LogisticaBackend.Middleware;
using LogisticaBackend.Services;
using LogisticaBackend.Services.Idempotencia;
using LogisticaBackend.Services.Movi;
using LogisticaBackend.SharePoint;
using LogisticaBackend.Validators;

var builder = WebApplication.CreateBuilder(args);

// 1. Controladores y Swagger
builder.Services.AddControllers(o =>
{
    o.Filters.Add<ValidarAntiforgeryFilter>(); // CSRF en todo POST/PUT/PATCH/DELETE
    o.Filters.Add<ValidacionFluentFilter>();
}).ConControladoresSegunEntorno(builder.Environment); // el controlador de soporte E2E solo existe en ese entorno
builder.Services.AddAntiforgeryLogistica();
builder.Services.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(o =>
    o.JsonSerializerOptions.Converters.Add(new TextoSinNulConverter())); // un NUL en el cuerpo es 400 (H18)
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new()
    {
        Title = "Logística & Movilidad API — Digitalización de Planillas de Gastos",
        Version = "v1",
        Description = "API RESTful de alto rendimiento para extracción OCR (Azure Document Intelligence), liquidación contable y consolidación en Excel."
    });
});

// 2. Manejo Global de Excepciones y ProblemDetails (RFC 7807)
builder.Services.AddProblemDetailsLogistica();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

// 3. Validación de DTOs con FluentValidation
builder.Services.AddValidatorsFromAssemblyContaining<GuardarPlanillaDtoValidator>();

// 4. Configuración Fuertemente Tipada de Azure Document Intelligence
// Se lee de user-secrets (desarrollo) o de variables de entorno AzureDocumentIntelligence__*.
// En Production la app no arranca sin Azure (ValidateOnStart), igual que con el almacén.
builder.Services.AddOpcionesAzureOcr(builder.Configuration);

// 5. Inyección Singleton de DocumentAnalysisClient (Reutilización de Sockets HTTP)
builder.Services.AddSingleton(sp =>
{
    var options = sp.GetRequiredService<IOptions<AzureOcrOptions>>().Value;
    var entorno = sp.GetRequiredService<IHostEnvironment>();
    ValidadorConfiguracion.ValidarAzure(options, entorno);

    if (string.IsNullOrWhiteSpace(options.Endpoint) || string.IsNullOrWhiteSpace(options.ApiKey))
    {
        // Solo fuera de Production: permite arrancar sin Azure; el OCR responderá 502.
        sp.GetRequiredService<ILogger<Program>>().LogWarning(
            "Azure Document Intelligence no está configurado. El OCR no funcionará en este entorno.");
        return new DocumentAnalysisClient(new Uri("https://no-configurado.invalid/"), new AzureKeyCredential("no-configurado"));
    }
    return new DocumentAnalysisClient(new Uri(options.Endpoint), new AzureKeyCredential(options.ApiKey));
});

// 6. Registro de Servicios de Dominio e Infraestructura
builder.Services.AddOptions<LiquidacionesOptions>()
    .Bind(builder.Configuration.GetSection(LiquidacionesOptions.SectionName))
    .Validate(o => o.TopeValorMonetario > 0 && o.TopeSaldo > 0 && o.MaximoRenglonesGasto > 0, "Liquidaciones: valores inválidos.")
    .Validate(o => o.PorcentajeFlete is >= 0m and < 1m, "Liquidaciones: PorcentajeFlete debe estar entre 0 y 1.")
    .Validate(o => Enum.IsDefined(o.RedondeoPorcentaje), "Liquidaciones: RedondeoPorcentaje debe ser Abajo o Cercano.")
    .ValidateOnStart();
builder.Services.AddScoped<IConciliacionService, ConciliacionService>();
builder.Services.AddOptions<AlertasOptions>()
    .Bind(builder.Configuration.GetSection(AlertasOptions.SectionName))
    .Validate(o => o.UmbralRojo >= 0m, "Alertas: UmbralRojo no puede ser negativo.")
    .Validate(o => o.DistanciaPHash is >= 0 and <= 64, "Alertas: DistanciaPHash debe estar entre 0 y 64.")
    .Validate(o => o.DiasPlazoPago > 0, "Alertas: DiasPlazoPago debe ser positivo.")
    .ValidateOnStart();
builder.Services.AddScoped<TareaAlertasDiaria>();
builder.Services.AddScoped<LogisticaBackend.Services.Expedientes.IExpedienteService, LogisticaBackend.Services.Expedientes.ExpedienteService>();
if (builder.Configuration.GetValue("Expediente:ReintentosActivos", true))
{
    builder.Services.AddHostedService<LogisticaBackend.Services.Expedientes.ExpedientesPendientesWorker>();
}
if (builder.Configuration.GetValue("Alertas:TareaDiariaActiva", true))
{
    builder.Services.AddHostedService<TareaAlertasDiariaWorker>();
}
builder.Services.AddSingleton<AperturaImagenes>();
builder.Services.AddScoped<RecepcionArchivosSoporte>();
builder.Services.AddSingleton<LogisticaBackend.Auth.PoliticaClaveConductor>();
builder.Services.AddSingleton<AlmacenFotosPerfil>();
builder.Services.AddOptions<ImagenesOptions>()
    .Bind(builder.Configuration.GetSection(ImagenesOptions.SectionName))
    .Validate(o => o.MaxMegapixeles is >= 1 and <= 500, "Imagenes: MaxMegapixeles debe estar entre 1 y 500.")
    .Validate(o => o.MaxMegapixelesSinEscalado >= 1 && o.MaxMegapixelesSinEscalado <= o.MaxMegapixeles,
        "Imagenes: MaxMegapixelesSinEscalado debe estar entre 1 y MaxMegapixeles.")
    .ValidateOnStart();
builder.Services.AddOptions<LecturaOptions>().Bind(builder.Configuration.GetSection(LecturaOptions.SectionName));
// Empresa:Nit (user-secrets): obligatorio en Production; sin él, A07 no se evalúa.
builder.Services.AddOptions<EmpresaOptions>()
    .Bind(builder.Configuration.GetSection(EmpresaOptions.SectionName))
    .Validate(o => string.IsNullOrWhiteSpace(o.Nit) || o.Nit.Trim() is { Length: >= 5 and <= 15 } n && n.All(char.IsAsciiDigit),
        "Empresa: Nit debe tener solo dígitos, sin DV.")
    .Validate(o => !builder.Environment.IsProduction() || !string.IsNullOrWhiteSpace(o.Nit), "Empresa: Nit es obligatorio en Production.")
    .ValidateOnStart();
builder.Services.AddScoped<BloqueoViaje>();
// H39: un mismo envío (Idempotency-Key) no repite la operación; las claves se borran a los 7 días.
builder.Services.AddScoped<FiltroIdempotencia>();
builder.Services.AddScoped<LimpiezaClavesIdempotencia>();
if (builder.Configuration.GetValue("Idempotencia:LimpiezaActiva", true))
{
    builder.Services.AddHostedService<LimpiezaClavesIdempotenciaWorker>();
}
builder.Services.AddScoped<IReevaluadorAlertas, ReevaluadorAlertas>();
builder.Services.AddScoped<IPlanillaOcrService, PlanillaOcrService>();
builder.Services.AddScoped<IExcelExportService, ExcelExportService>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IAuditoriaService, AuditoriaService>();
builder.Services.AddScoped<ICuentaConductorService, CuentaConductorService>();

// Lectura de soportes (fase 2, bloque 6): QR de la DIAN con ZXing.Net y, si falta, Azure (prebuilt).
builder.Services.AddScoped<LogisticaBackend.Services.LecturaSoportes.ILectorDocumentosAzure, LogisticaBackend.Services.LecturaSoportes.LectorDocumentosAzure>();
builder.Services.AddScoped<LogisticaBackend.Services.LecturaSoportes.LectorSoportes>();
builder.Services.AddScoped<LogisticaBackend.Services.LecturaSoportes.TurnoLecturaSoportes>();
builder.Services.AddOptions<LecturaOptions>()
    .Validate(o => o.Intervalo >= TimeSpan.FromSeconds(5), "Lectura: Intervalo debe ser de al menos 5 segundos.")
    .ValidateOnStart();
if (builder.Configuration.GetValue("Lectura:WorkerActivo", true))
{
    builder.Services.AddHostedService<LogisticaBackend.Services.LecturaSoportes.LecturaSoportesWorker>();
}

// Almacén de fotos de soportes y planillas (fase 2). La ruta se resuelve aquí para que la app no
// arranque si falta en Production o si cae dentro de la carpeta de la aplicación.
builder.Services.AddOptions<AlmacenOptions>()
    .Bind(builder.Configuration.GetSection(AlmacenOptions.SectionName))
    .Validate(o => o.TamanoMaximoBytes > 0, "Almacen: TamanoMaximoBytes debe ser positivo.")
    .ValidateOnStart();
var opcionesAlmacen = builder.Configuration.GetSection(AlmacenOptions.SectionName).Get<AlmacenOptions>() ?? new AlmacenOptions();
var rutaAlmacen = opcionesAlmacen.RutaEfectiva(builder.Environment);
// Sitio Viajes de SharePoint (fase 2). Con SharePoint:Habilitado = false (por defecto) usa el
// falso en memoria fuera de Production (CI y desarrollo sin tenant); en Production no hace nada
// y avisa en el log.
builder.Services.AddSitioViajes(builder.Configuration, builder.Environment);

builder.Services.AddSingleton<IAlmacenArchivos>(sp =>
    new AlmacenArchivosDisco(rutaAlmacen, sp.GetRequiredService<IOptions<AlmacenOptions>>().Value.TamanoMaximoBytes,
        sp.GetRequiredService<IOptions<ImagenesOptions>>().Value));

// 7. Base de Datos PostgreSQL con Entity Framework Core (obligatoria).
// En Production se niega a arrancar si falta la cadena o contiene valores de ejemplo.
builder.Services.AddDbContext<AppDbContext>((sp, options) => options.UseNpgsql(
    ValidadorConfiguracion.ObtenerCadenaConexion(sp.GetRequiredService<IConfiguration>(), sp.GetRequiredService<IHostEnvironment>())));

// 7b. Identidad: ASP.NET Core Identity + cookie de sesión + 2FA obligatorio + políticas.
builder.Services.AddIdentidadLogistica(builder.Configuration);

// 8. Health Checks para Monitoreo de Liveness y Readiness
builder.Services.AddHealthChecks()
    .AddCheck<BaseDatosHealthCheck>("database", tags: new[] { "ready" });

// 9. Límite de peticiones: login por IP y por usuario, OCR por usuario y global (Microsoft.AspNetCore.RateLimiting).
builder.Services.AddLimitesPeticiones(builder.Configuration);
// Movi: asistente con Claude (o Gemini con Movi:Proveedor), solo desde el backend. Sin clave queda "no disponible".
builder.Services.AddMovi(builder.Configuration);

// 9b. IP real detrás de Caddy. Solo se confía en el proxy local (loopback) y en los proxies
// listados en Proxy:ProxiesConocidos (p. ej. la IP del contenedor de Caddy).
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.ForwardLimit = 1;
    foreach (var ip in builder.Configuration.GetSection("Proxy:ProxiesConocidos").Get<string[]>() ?? Array.Empty<string>())
    {
        o.KnownProxies.Add(System.Net.IPAddress.Parse(ip));
    }
});

// 9c. Límites de tamaño: 1 MB por defecto; solo los endpoints que suben archivos amplían a 10 MB.
const long TamanoMaximoCuerpo = 1024 * 1024;
builder.WebHost.ConfigureKestrel(k =>
{
    k.AddServerHeader = false; // no revelar el servidor
    k.Limits.MaxRequestBodySize = TamanoMaximoCuerpo;
    k.Limits.MaxRequestHeadersTotalSize = 32 * 1024;
    k.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(30);
});
builder.Services.Configure<FormOptions>(o =>
{
    o.MultipartBodyLengthLimit = TamanoMaximoCuerpo;
    o.ValueCountLimit = 50;
    o.ValueLengthLimit = 64 * 1024;
    o.MultipartHeadersLengthLimit = 16 * 1024;
    o.MemoryBufferThreshold = 64 * 1024;
});

// 10. CORS: orígenes desde Cors:OrigenesPermitidos, sin comodines. Con el despliegue en el mismo
// origen (Caddy) la lista puede quedar vacía: el navegador no necesita CORS.
var origenesPermitidos = builder.Configuration.GetSection("Cors:OrigenesPermitidos").Get<string[]>() ?? Array.Empty<string>();
if (origenesPermitidos.Any(o => o.Contains('*')))
{
    throw new InvalidOperationException("Cors:OrigenesPermitidos no admite comodines.");
}
builder.Services.AddCors(options =>
{
    options.AddPolicy(PoliticaCors, policy =>
    {
        policy.WithOrigins(origenesPermitidos)
              .AllowCredentials()
              .WithMethods("GET", "POST", "PUT", "DELETE")
              .WithHeaders("Content-Type", "Accept", ConfiguracionAntiforgery.NombreEncabezado)
              .WithExposedHeaders("Retry-After", "Content-Disposition")
              .SetPreflightMaxAge(TimeSpan.FromMinutes(10));
    });
});

// 11. HSTS fuera de Development (Caddy termina TLS; X-Forwarded-Proto evita bucles de redirección).
builder.Services.AddHsts(o =>
{
    o.MaxAge = TimeSpan.FromDays(365);
    o.IncludeSubDomains = true;
    o.Preload = false;
});

// 12. Entorno E2E (ASPNETCORE_ENVIRONMENT=E2E): falsos de Azure y del reloj. Fuera de E2E no hace nada.
builder.Services.AddEntornoE2E(builder.Configuration, builder.Environment);

var app = builder.Build();

// Antes de tocar la base: el controlador E2E fuera de E2E, o un E2E sin aislar, no arrancan.
EntornoE2E.VerificarArranque(app);

app.UseForwardedHeaders(); // primero: el resto del pipeline ve la IP real
app.UseEncabezadosSeguridad(app.Environment);

// Falla rápido: sin cadena de conexión válida la aplicación no arranca.
ValidadorConfiguracion.ObtenerCadenaConexion(app.Configuration, app.Environment);
ValidadorConfiguracion.ValidarDataProtection(app.Configuration, app.Environment);
await InicializadorBaseDatos.InicializarAsync(app.Services);

// Pipeline de Middleware
app.UseExceptionHandler();
app.UseStatusCodePages(); // 404/405/415 sin cuerpo también responden ProblemDetails en español
app.UseSinCaracterNul(); // un NUL en la ruta o la consulta es 400 (H18)

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(c =>
    {
        c.SwaggerEndpoint("/swagger/v1/swagger.json", "Logística API v1");
    });
}

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
    app.UseHttpsRedirection();
}
app.UseCors(PoliticaCors);

app.UseAuthentication();
app.UseSesionConductor(); // en /api/conductor la sesión es la del conductor, nunca la del panel
app.UseRateLimiter(); // después de autenticar: los límites por usuario usan la sesión
app.UseAuthorization();
app.UseMarcaMovi(); // confirmación de una tarjeta de Movi: la auditoría la anota "con ayuda de Movi"

app.MapControllers();

// Endpoints de Health Check
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") }).AllowAnonymous();

await app.RunAsync();

// Expuesto para WebApplicationFactory en las pruebas de integración.
public partial class Program
{
    private const string PoliticaCors = "Frontend";
}
