using System.Text.Json;
using System.Text.Json.Nodes;
using LogisticaBackend.Services.Movi;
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
    /// <summary>Entró solo con la contraseña porque el equipo estaba recordado.</summary>
    public const string SegundoFactorOmitido = "SegundoFactorOmitido";
    public const string EquipoOlvidado = "EquipoOlvidado";
    public const string FotoPerfilCambiada = "FotoPerfilCambiada";
    public const string FotoPerfilQuitada = "FotoPerfilQuitada";
    public const string Logout = "Logout";
    public const string CambioPassword = "CambioPassword";
    public const string DosFactoresConfigurado = "DosFactoresConfigurado";
    public const string DosFactoresReiniciado = "DosFactoresReiniciado";
    public const string CodigosRecuperacionRegenerados = "CodigosRecuperacionRegenerados";
    /// <summary>Un Administrador cerró una o todas las sesiones de un usuario.</summary>
    public const string SesionesCerradas = "SesionesCerradas";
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

    // App web del conductor. Nunca se audita el código temporal ni la clave.
    public const string ConductorAccesoCreado = "ConductorAccesoCreado";
    public const string ConductorAccesoRestablecido = "ConductorAccesoRestablecido";
    public const string ConductorAccesoQuitado = "ConductorAccesoQuitado";
    public const string ConductorIngresoExitoso = "ConductorIngresoExitoso";
    public const string ConductorIngresoFallido = "ConductorIngresoFallido";
    public const string ConductorBloqueado = "ConductorBloqueado";
    public const string ConductorClaveCambiada = "ConductorClaveCambiada";
    public const string ConductorSalio = "ConductorSalio";
    public const string ConductorConsentimientoAceptado = "ConductorConsentimientoAceptado";
    public const string ViajeEnviadoARevisionDesdeAppWeb = "ViajeEnviadoARevisionDesdeAppWeb";
    public const string CuentaMicrosoftVinculada = "CuentaMicrosoftVinculada";
    public const string CuentaMicrosoftDesvinculada = "CuentaMicrosoftDesvinculada";
    public const string VehiculoCreado = "VehiculoCreado";
    public const string VehiculoDesactivado = "VehiculoDesactivado";
    public const string ViajeAbierto = "ViajeAbierto";
    public const string TrasladoRegistrado = "TrasladoRegistrado";
    /// <summary>Un viaje del panel pasó de liquidarse con la planilla a liquidarse con soportes.</summary>
    public const string ViajeLiquidaConSoportes = "ViajeLiquidaConSoportes";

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
    /// <summary>Un usuario editó un elemento de SharePoint que no creó: el cambio no se procesa.</summary>
    public const string EdicionAjenaSharePoint = "EdicionAjenaSharePoint";
    /// <summary>Un Administrador revisó las ediciones ajenas de un elemento y lo liberó.</summary>
    public const string ElementoSharePointLiberado = "ElementoSharePointLiberado";
    public const string ErrorSincronizacionSharePoint = "ErrorSincronizacionSharePoint";
    public const string ErrorPublicacionSharePoint = "ErrorPublicacionSharePoint";
    public const string SoporteAceptado = "SoporteAceptado";
    public const string SoporteRechazado = "SoporteRechazado";

    // Carga de soportes desde la oficina
    public const string SoporteCargadoPorOficina = "SoporteCargadoPorOficina";
    public const string SoporteCargadoEditado = "SoporteCargadoEditado";
    public const string SoporteCargadoBorrado = "SoporteCargadoBorrado";
    /// <summary>Alguien aceptó un soporte que cargó él mismo (solo con Seguridad:PermitirAprobarLoCargado y justificación).</summary>
    public const string SoporteAceptadoPorQuienLoCargo = "SoporteAceptadoPorQuienLoCargo";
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
    /// <summary>
    /// Agrega el evento al mismo DbContext de la operación (fase 3, bloque 7): se guarda con su
    /// SaveChanges y dentro de su transacción. Si la operación se revierte, el evento también; si el
    /// evento no se puede guardar, la operación no se confirma. Quien llama debe guardar después.
    /// </summary>
    void Registrar(
        string accion,
        bool exito,
        Guid? usuarioId = null,
        string? entidad = null,
        string? entidadId = null,
        object? detalle = null);

    /// <summary>
    /// Guarda el evento ya, en su propia conexión, fuera de cualquier transacción. Solo para lo que
    /// debe quedar aunque la operación no se haga: intentos fallidos de autenticación y bloqueos,
    /// eventos de autenticación sin transacción de datos, soportes sospechosos, errores de
    /// sincronización, publicación o expediente, y descargas.
    /// </summary>
    Task RegistrarAparteAsync(
        string accion,
        bool exito,
        Guid? usuarioId = null,
        string? entidad = null,
        string? entidadId = null,
        object? detalle = null,
        CancellationToken cancellationToken = default);

    /// <summary>Arma el evento sin guardarlo ni agregarlo a ningún contexto.</summary>
    RegistroAuditoria Crear(string accion, bool exito, Guid? usuarioId = null, string? entidad = null,
        string? entidadId = null, object? detalle = null);
}

/// <summary>
/// Auditoría de solo inserción. Por defecto el evento va en la transacción de la operación
/// (<see cref="Registrar"/>); <see cref="RegistrarAparteAsync"/> usa un DbContext propio para lo que
/// debe quedar aunque la operación falle.
/// </summary>
public sealed class AuditoriaService : IAuditoriaService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly AppDbContext _db;
    private readonly IServiceScopeFactory _scopes;
    private readonly IHttpContextAccessor _http;
    private readonly TimeProvider _reloj;

    public AuditoriaService(AppDbContext db, IServiceScopeFactory scopes, IHttpContextAccessor http, TimeProvider reloj)
    {
        _db = db;
        _scopes = scopes;
        _http = http;
        _reloj = reloj;
    }

    public void Registrar(string accion, bool exito, Guid? usuarioId = null, string? entidad = null,
        string? entidadId = null, object? detalle = null) =>
        _db.Auditoria.Add(Crear(accion, exito, usuarioId, entidad, entidadId, detalle));

    public async Task RegistrarAparteAsync(string accion, bool exito, Guid? usuarioId = null, string? entidad = null,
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
        Detalle = SerializarDetalle(detalle),
        Exito = exito,
    };

    /// <summary>Si la acción se confirmó desde una tarjeta de Movi, el detalle lo dice: la hizo la persona con ayuda de Movi.</summary>
    private string? SerializarDetalle(object? detalle)
    {
        if (!_http.HttpContext.ConAyudaDeMovi()) return detalle is null ? null : JsonSerializer.Serialize(detalle, Json);

        var nodo = detalle is null ? new JsonObject() : JsonSerializer.SerializeToNode(detalle, Json);
        var objeto = nodo as JsonObject ?? new JsonObject { ["detalle"] = nodo };
        objeto["conAyudaDe"] = "Movi";
        return objeto.ToJsonString(Json);
    }
}
