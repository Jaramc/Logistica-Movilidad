using System.Text.Json;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;

namespace LogisticaBackend.Services;

/// <summary>Acciones auditadas. Texto estable: se usa para filtrar en la consulta.</summary>
public static class AccionesAuditoria
{
    public const string LoginExitoso = "LoginExitoso";
    public const string LoginFallido = "LoginFallido";
    public const string CuentaBloqueada = "CuentaBloqueada";
    public const string SegundoFactorExitoso = "SegundoFactorExitoso";
    public const string SegundoFactorFallido = "SegundoFactorFallido";
    public const string Logout = "Logout";
    public const string CambioPassword = "CambioPassword";
    public const string DosFactoresConfigurado = "DosFactoresConfigurado";
    public const string DosFactoresReiniciado = "DosFactoresReiniciado";
    public const string CodigosRecuperacionRegenerados = "CodigosRecuperacionRegenerados";
    public const string UsuarioCreado = "UsuarioCreado";
    public const string PasswordTemporalRegenerada = "PasswordTemporalRegenerada";
    public const string RolCambiado = "RolCambiado";
    public const string UsuarioDesactivado = "UsuarioDesactivado";
    public const string UsuarioActivado = "UsuarioActivado";
    public const string PlanillaGuardada = "PlanillaGuardada";
    public const string ConsolidadoDescargado = "ConsolidadoDescargado";
    public const string SaldoInicialRegistrado = "SaldoInicialRegistrado";
    public const string ViajeCerrado = "ViajeCerrado";
    public const string ViajeReabierto = "ViajeReabierto";
    public const string PagoRegistrado = "PagoRegistrado";
    public const string AjusteRegistrado = "AjusteRegistrado";
    public const string ConductorCreado = "ConductorCreado";
    public const string ConductorActualizado = "ConductorActualizado";
    public const string ConductorDesactivado = "ConductorDesactivado";
    public const string CuentaMicrosoftVinculada = "CuentaMicrosoftVinculada";
    public const string CuentaMicrosoftDesvinculada = "CuentaMicrosoftDesvinculada";
    public const string VehiculoCreado = "VehiculoCreado";
    public const string VehiculoDesactivado = "VehiculoDesactivado";
    public const string ViajeAbierto = "ViajeAbierto";
    public const string TrasladoRegistrado = "TrasladoRegistrado";

    // Sincronización con SharePoint (fase 2)
    public const string ViajeAbiertoDesdeApp = "ViajeAbiertoDesdeApp";
    public const string ViajeEnviadoARevisionDesdeApp = "ViajeEnviadoARevisionDesdeApp";
    public const string PlanillaAppSinLectura = "PlanillaAppSinLectura";
    public const string SoporteRecibido = "SoporteRecibido";
    public const string SoporteEditadoDespuesDeEnviar = "SoporteEditadoDespuesDeEnviar";
    public const string SoporteSospechoso = "SoporteSospechoso";
    public const string ReporteConductorRecibido = "ReporteConductorRecibido";
    public const string PerfilSharePointVinculado = "PerfilSharePointVinculado";
    public const string ElementoSharePointEliminado = "ElementoSharePointEliminado";
    public const string ErrorSincronizacionSharePoint = "ErrorSincronizacionSharePoint";
    public const string ErrorPublicacionSharePoint = "ErrorPublicacionSharePoint";
    public const string SoporteAceptado = "SoporteAceptado";
    public const string SoporteRechazado = "SoporteRechazado";
    public const string ReporteConductorAtendido = "ReporteConductorAtendido";

    // Conciliación (fase 3)
    public const string JustificacionRegistrada = "JustificacionRegistrada";
    public const string JustificacionAnulada = "JustificacionAnulada";
    public const string AlertaResuelta = "AlertaResuelta";
    public const string AlertaReabierta = "AlertaReabierta";
    public const string AlertaDecidida = "AlertaDecidida";
    public const string ExpedienteGenerado = "ExpedienteGenerado";
    public const string ExpedienteFallido = "ExpedienteFallido";
}

public interface IAuditoriaService
{
    /// <summary>Inserta un evento. No existe ninguna operación para modificar o borrar.</summary>
    Task RegistrarAsync(
        string accion,
        bool exito,
        Guid? usuarioId = null,
        string? entidad = null,
        string? entidadId = null,
        object? detalle = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Arma el evento sin guardarlo, para que quien llama lo agregue a su propio contexto y quede en
    /// la misma transacción que el cambio (si el cambio se revierte, el evento también).
    /// </summary>
    RegistroAuditoria Crear(string accion, bool exito, Guid? usuarioId = null, string? entidad = null,
        string? entidadId = null, object? detalle = null);
}

/// <summary>
/// Inserta en un DbContext propio (scope nuevo) para no mezclar la auditoría con cambios
/// pendientes de la petición, y para que el evento quede aunque la operación principal falle.
/// </summary>
public sealed class AuditoriaService : IAuditoriaService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IServiceScopeFactory _scopes;
    private readonly IHttpContextAccessor _http;
    private readonly TimeProvider _reloj;

    public AuditoriaService(IServiceScopeFactory scopes, IHttpContextAccessor http, TimeProvider reloj)
    {
        _scopes = scopes;
        _http = http;
        _reloj = reloj;
    }

    public async Task RegistrarAsync(string accion, bool exito, Guid? usuarioId = null, string? entidad = null,
        string? entidadId = null, object? detalle = null, CancellationToken cancellationToken = default)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        db.Auditoria.Add(Crear(accion, exito, usuarioId, entidad, entidadId, detalle));

        // CancellationToken.None: el registro se completa aunque el cliente cancele la petición.
        await db.SaveChangesAsync(CancellationToken.None);
    }

    public RegistroAuditoria Crear(string accion, bool exito, Guid? usuarioId = null, string? entidad = null,
        string? entidadId = null, object? detalle = null) => new()
    {
        FechaUtc = _reloj.GetUtcNow().UtcDateTime,
        UsuarioId = usuarioId,
        Accion = accion,
        Entidad = entidad,
        EntidadId = entidadId,
        Ip = _http.HttpContext?.Connection.RemoteIpAddress?.ToString(),
        Detalle = detalle is null ? null : JsonSerializer.Serialize(detalle, Json),
        Exito = exito,
    };
}
