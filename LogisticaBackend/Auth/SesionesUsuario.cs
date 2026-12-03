using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using LogisticaBackend.Configuration;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LogisticaBackend.Auth;

/// <summary>
/// Sesiones vigentes vistas hace pocos segundos, para no consultar la base en cada petición. Revocar la vacía
/// entera (es raro y barato). Vive en la memoria del proceso: con varias instancias, las demás tardan a lo sumo
/// <see cref="Vigencia"/> en enterarse.
/// </summary>
public sealed class CacheSesiones
{
    public static readonly TimeSpan Vigencia = TimeSpan.FromSeconds(5);
    private const int MaximoEntradas = 10_000;

    private readonly Lock _candado = new();
    // Reloj monotónico y no TimeProvider: mover el reloj no debe alargar la caché.
    private readonly Dictionary<Guid, long> _vigentesHasta = new();
    private long _version;

    /// <summary>Se lee antes de consultar la base y se entrega a <see cref="Guardar"/>.</summary>
    public long Version { get { lock (_candado) return _version; } }

    public bool EstaVigente(Guid id)
    {
        lock (_candado) return _vigentesHasta.TryGetValue(id, out var hasta) && Environment.TickCount64 < hasta;
    }

    /// <summary>No guarda si hubo una revocación desde <paramref name="version"/>: lo leído puede ser anterior a ella.</summary>
    public void Guardar(Guid id, long version)
    {
        lock (_candado)
        {
            if (version != _version) return;
            if (_vigentesHasta.Count >= MaximoEntradas) _vigentesHasta.Clear();
            _vigentesHasta[id] = Environment.TickCount64 + (long)Vigencia.TotalMilliseconds;
        }
    }

    public void Limpiar()
    {
        lock (_candado)
        {
            _version++;
            _vigentesHasta.Clear();
        }
    }
}

/// <summary>Crea, valida, lista y revoca las sesiones guardadas en el servidor (H08, H09).</summary>
public sealed class SesionesUsuario(AppDbContext db, CacheSesiones cache, TimeProvider reloj, IOptions<SeguridadOptions> seguridad)
{
    private static readonly TimeSpan PrecisionUltimoUso = TimeSpan.FromMinutes(1);

    /// <summary>Las vencidas o revocadas se conservan este tiempo y luego se borran.</summary>
    public static readonly TimeSpan Conservacion = TimeSpan.FromDays(30);

    private DateTime Ahora => reloj.GetUtcNow().UtcDateTime;

    public async Task<Guid> CrearAsync(Guid usuarioId, HttpContext http)
    {
        var ahora = Ahora;
        var sesion = new SesionUsuario
        {
            Id = new Guid(RandomNumberGenerator.GetBytes(16)),
            UsuarioId = usuarioId,
            CreadaEn = ahora,
            UltimoUsoEn = ahora,
            Ip = AbreviarIp(http.Connection.RemoteIpAddress),
            Agente = AbreviarAgente(http.Request.Headers.UserAgent.ToString()),
        };
        db.SesionesUsuario.Add(sesion);
        await db.SaveChangesAsync();
        return sesion.Id;
    }

    /// <summary>La sesión existe, es de ese usuario, no está revocada y el usuario sigue activo.</summary>
    public async Task<bool> EsValidaAsync(Guid id, Guid usuarioId, CancellationToken ct)
    {
        if (cache.EstaVigente(id)) return true;

        var version = cache.Version;
        var sesion = await db.SesionesUsuario.AsNoTracking()
            .Where(s => s.Id == id && s.UsuarioId == usuarioId && s.RevocadaEn == null && s.Usuario!.Activo)
            .Select(s => new { s.UltimoUsoEn })
            .FirstOrDefaultAsync(ct);
        if (sesion is null) return false;
        cache.Guardar(id, version);

        var ahora = Ahora;
        if (ahora - sesion.UltimoUsoEn >= PrecisionUltimoUso)
        {
            await db.SesionesUsuario.Where(s => s.Id == id && s.UltimoUsoEn < ahora)
                .ExecuteUpdateAsync(c => c.SetProperty(s => s.UltimoUsoEn, ahora), ct);
        }
        return true;
    }

    /// <summary>Las que todavía pueden usarse: sin revocar y dentro de la inactividad y la duración máxima.</summary>
    public Task<List<SesionUsuario>> ActivasAsync(Guid usuarioId, CancellationToken ct)
    {
        var desdeCreada = Ahora - seguridad.Value.DuracionMaximaSesion;
        var desdeUso = Ahora - seguridad.Value.InactividadSesion - PrecisionUltimoUso;
        return db.SesionesUsuario.AsNoTracking()
            .Where(s => s.UsuarioId == usuarioId && s.RevocadaEn == null && s.CreadaEn > desdeCreada && s.UltimoUsoEn > desdeUso)
            .OrderByDescending(s => s.UltimoUsoEn).ThenBy(s => s.Id)
            .ToListAsync(ct);
    }

    /// <summary>
    /// Revoca todas las del usuario, menos <paramref name="salvo"/>. Dentro de una transacción, quien llama debe
    /// vaciar la caché (<see cref="OlvidarCache"/>) después del commit: antes, otra petición la volvería a llenar.
    /// </summary>
    public async Task<int> RevocarTodasAsync(Guid usuarioId, Guid? salvo = null)
    {
        var ahora = Ahora;
        var n = await db.SesionesUsuario
            .Where(s => s.UsuarioId == usuarioId && s.RevocadaEn == null && (salvo == null || s.Id != salvo))
            .ExecuteUpdateAsync(c => c.SetProperty(s => s.RevocadaEn, ahora));
        cache.Limpiar();
        return n;
    }

    /// <summary>Revoca una. Misma regla de la caché que <see cref="RevocarTodasAsync"/>.</summary>
    public async Task<bool> RevocarAsync(Guid id, Guid usuarioId)
    {
        var ahora = Ahora;
        var n = await db.SesionesUsuario
            .Where(s => s.Id == id && s.UsuarioId == usuarioId && s.RevocadaEn == null)
            .ExecuteUpdateAsync(c => c.SetProperty(s => s.RevocadaEn, ahora));
        cache.Limpiar();
        return n > 0;
    }

    public void OlvidarCache() => cache.Limpiar();

    /// <summary>Borra las revocadas o vencidas hace más de 30 días.</summary>
    public Task<int> LimpiarAntiguasAsync(CancellationToken ct)
    {
        var limite = Ahora - Conservacion;
        var limiteCreada = limite - seguridad.Value.DuracionMaximaSesion;
        return db.SesionesUsuario
            .Where(s => s.RevocadaEn < limite || s.CreadaEn < limiteCreada)
            .ExecuteDeleteAsync(ct);
    }

    /// <summary>IPv4: los tres primeros octetos. IPv6: el prefijo /48.</summary>
    public static string? AbreviarIp(IPAddress? ip)
    {
        if (ip is null) return null;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        var b = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetwork) return $"{b[0]}.{b[1]}.{b[2]}.x";
        Array.Clear(b, 6, b.Length - 6);
        return new IPAddress(b) + "/48";
    }

    /// <summary>Solo nombres de una lista fija: el texto que manda el navegador nunca se guarda.</summary>
    public static string AbreviarAgente(string agente)
    {
        bool Tiene(string s) => agente.Contains(s, StringComparison.OrdinalIgnoreCase);
        // El orden importa: Edge y Opera dicen "Chrome", y Chrome dice "Safari".
        var navegador = Tiene("Edg") ? "Edge" : Tiene("OPR/") ? "Opera" : Tiene("Firefox/") || Tiene("FxiOS") ? "Firefox"
            : Tiene("Chrome/") || Tiene("CriOS") ? "Chrome" : Tiene("Safari/") ? "Safari" : "Otro navegador";
        var sistema = Tiene("iPhone") || Tiene("iPad") ? "iOS" : Tiene("Android") ? "Android" : Tiene("Windows") ? "Windows"
            : Tiene("Mac OS X") ? "macOS" : Tiene("Linux") ? "Linux" : null;
        return sistema is null ? navegador : $"{navegador} en {sistema}";
    }
}

/// <summary>Al arrancar y cada 24 horas borra las sesiones antiguas.</summary>
public sealed class LimpiezaSesionesWorker(IServiceScopeFactory scopes, ILogger<LimpiezaSesionesWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var temporizador = new PeriodicTimer(TimeSpan.FromHours(24));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var borradas = await scope.ServiceProvider.GetRequiredService<SesionesUsuario>().LimpiarAntiguasAsync(stoppingToken);
                log.LogInformation("Limpieza de sesiones: {Sesiones} borradas.", borradas);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogError(ex, "Falló la limpieza de sesiones; se intenta de nuevo en 24 horas.");
            }
        }
        while (await temporizador.WaitForNextTickAsync(stoppingToken));
    }
}
