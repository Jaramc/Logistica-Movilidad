using System.Net;
using System.Text.Json;
using LogisticaBackend.Auth;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Services;
using LogisticaBackend.Tests.Integracion.Infraestructura;
using LogisticaBackend.Tests.Soporte;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;

namespace LogisticaBackend.Tests.Integracion;

/// <summary>
/// "Recordar este equipo" en el 2FA. Con el intervalo de validación de producción (5 min): Identity solo
/// compararía el security stamp pasado ese tiempo, y aquí todo ocurre en segundos.
/// </summary>
[Collection(ColeccionIntegracion.Nombre)]
public class EquipoRecordadoTests(PostgresFixture postgres)
{
    private readonly FabricaApi _fabrica = Fabricas.SesionesComoProduccion(postgres);

    private static Task<HttpResponseMessage> LoginAsync(ClienteApi cliente, UsuarioPrueba usuario, string? password = null) =>
        cliente.PostAsync("/api/auth/login", new { email = usuario.Email, password = password ?? usuario.Password });

    private static async Task<bool> PideCodigoAsync(ClienteApi cliente, UsuarioPrueba usuario, string? password = null)
    {
        var r = await LoginAsync(cliente, usuario, password);
        r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
        return (await r.JsonAsync()).GetProperty("requiere2fa").GetBoolean();
    }

    /// <summary>Entra con contraseña y código, con o sin la casilla. Devuelve la respuesta del segundo paso.</summary>
    private static async Task<HttpResponseMessage> EntrarAsync(
        WebApplicationFactory<Program> fabrica, ClienteApi cliente, UsuarioPrueba usuario, bool recordar, DateTimeOffset? ahora = null)
    {
        (await PideCodigoAsync(cliente, usuario)).ShouldBeTrue();
        // El TOTP no se puede reutilizar: se olvida el último paso aceptado.
        await Sembrador.EnScopeAsync(fabrica, sp => sp.GetRequiredService<AppDbContext>().UserTokens
            .Where(t => t.UserId == usuario.Id && t.Name == TotpSinReutilizacionProvider.NombreUltimoPaso).ExecuteDeleteAsync());
        var codigo = Totp.CodigoEnPaso(usuario.ClaveTotp!, TotpSinReutilizacionProvider.PasoDe(ahora ?? DateTimeOffset.UtcNow));
        var r = await cliente.PostAsync("/api/auth/login-2fa", new { codigo, recordarEquipo = recordar });
        r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
        return r;
    }

    private async Task<(ClienteApi Cliente, UsuarioPrueba Usuario)> EquipoRecordadoAsync(string rol = Roles.Consulta)
    {
        var usuario = await Sembrador.CrearUsuarioAsync(_fabrica, rol);
        var cliente = new ClienteApi(_fabrica);
        await EntrarAsync(_fabrica, cliente, usuario, recordar: true);
        return (cliente, usuario);
    }

    private static async Task<JsonElement> MeAsync(ClienteApi cliente)
    {
        var r = await cliente.GetAsync("/api/auth/me");
        r.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await r.JsonAsync();
    }

    private Task<List<RegistroAuditoria>> AuditoriaAsync(Guid usuarioId, string accion) =>
        Sembrador.EnScopeAsync(_fabrica, sp => sp.GetRequiredService<AppDbContext>().Auditoria.AsNoTracking()
            .Where(a => a.UsuarioId == usuarioId && a.Accion == accion).ToListAsync());

    [Fact]
    public async Task ConLaCasilla_ElSiguienteLoginNoPideCodigo_YLaSesionEsCompleta()
    {
        var (cliente, usuario) = await EquipoRecordadoAsync();
        (await cliente.PostAsync("/api/auth/logout")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await cliente.GetAsync("/api/auth/me")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await AuditoriaAsync(usuario.Id, AccionesAuditoria.SegundoFactorOmitido)).ShouldBeEmpty();

        (await PideCodigoAsync(cliente, usuario)).ShouldBeFalse();

        var me = await MeAsync(cliente);
        me.GetProperty("sesionConMfa").GetBoolean().ShouldBeTrue();
        me.GetProperty("equipoRecordado").GetBoolean().ShouldBeTrue();
        (await cliente.GetAsync("/api/viajes")).StatusCode.ShouldBe(HttpStatusCode.OK);

        var omitido = (await AuditoriaAsync(usuario.Id, AccionesAuditoria.SegundoFactorOmitido)).ShouldHaveSingleItem();
        omitido.Detalle.ShouldNotBeNull().ShouldContain("equipo_recordado");
    }

    [Fact]
    public async Task ConElEquipoRecordado_LaContrasenaSigueSiendoObligatoria()
    {
        var (cliente, usuario) = await EquipoRecordadoAsync();
        await cliente.PostAsync("/api/auth/logout");

        (await LoginAsync(cliente, usuario, "no es esta contraseña")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await cliente.GetAsync("/api/auth/me")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task SinLaCasilla_ElSiguienteLoginPideCodigo_YNoHayCookie()
    {
        var usuario = await Sembrador.CrearUsuarioAsync(_fabrica, Roles.Consulta);
        var cliente = new ClienteApi(_fabrica);
        await EntrarAsync(_fabrica, cliente, usuario, recordar: false);
        cliente.Cookies.GetCookies(ClienteApi.Base)[ConfiguracionIdentidad.NombreCookieRecordar].ShouldBeNull();
        (await MeAsync(cliente)).GetProperty("equipoRecordado").GetBoolean().ShouldBeFalse();
        await cliente.PostAsync("/api/auth/logout");

        (await PideCodigoAsync(cliente, usuario)).ShouldBeTrue();
        (await cliente.GetAsync("/api/viajes")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task SinElCampo_ComoUnClienteAnterior_NoSeRecuerda()
    {
        var (cliente, usuario) = await Sembrador.SesionAsync(_fabrica, Roles.Consulta);
        (await PideCodigoAsync(cliente, usuario)).ShouldBeTrue();
    }

    [Fact]
    public async Task LaCookie_EsHostSecureHttpOnlyStrict_YDura30Dias()
    {
        var usuario = await Sembrador.CrearUsuarioAsync(_fabrica, Roles.Consulta);
        var r = await EntrarAsync(_fabrica, new ClienteApi(_fabrica), usuario, recordar: true);

        var cookie = r.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-logistica-recordar=", StringComparison.Ordinal));
        var atributos = cookie.Split("; ").Skip(1).ToList();
        atributos.ShouldContain("path=/");
        atributos.ShouldContain("secure");
        atributos.ShouldContain("samesite=strict");
        atributos.ShouldContain("httponly");
        atributos.ShouldNotContain(a => a.StartsWith("domain", StringComparison.OrdinalIgnoreCase));
        var vence = DateTimeOffset.Parse(atributos.Single(a => a.StartsWith("expires=", StringComparison.Ordinal))[8..], System.Globalization.CultureInfo.InvariantCulture);
        (vence - DateTimeOffset.UtcNow.AddDays(30)).Duration().ShouldBeLessThan(TimeSpan.FromMinutes(5));
    }

    [Fact]
    public async Task CambiarLaPropiaContrasena_OlvidaElEquipo_SinCerrarLaSesionActual()
    {
        var (cliente, usuario) = await EquipoRecordadoAsync();
        var nueva = "Zx9" + Guid.NewGuid().ToString("N");
        (await cliente.PostAsync("/api/auth/cambiar-password", new { passwordActual = usuario.Password, passwordNueva = nueva }))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // El validador de Identity, al rechazar el recuerdo, cerraría también esta sesión.
        (await MeAsync(cliente)).GetProperty("equipoRecordado").GetBoolean().ShouldBeFalse();
        (await MeAsync(cliente)).GetProperty("sesionConMfa").GetBoolean().ShouldBeTrue();

        await cliente.PostAsync("/api/auth/logout");
        (await PideCodigoAsync(cliente, usuario, nueva)).ShouldBeTrue();
    }

    [Theory]
    [InlineData("rol")]
    [InlineData("reactivar")]
    [InlineData("reiniciar-2fa")]
    [InlineData("password-temporal")]
    public async Task CambiosDelAdministrador_OlvidanElEquipo(string cambio)
    {
        var (cliente, usuario) = await EquipoRecordadoAsync();
        await cliente.PostAsync("/api/auth/logout");
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        var ruta = $"/api/usuarios/{usuario.Id}/";
        var password = usuario.Password;
        HttpResponseMessage r;
        switch (cambio)
        {
            case "rol":
                r = await admin.PutAsync(ruta + "rol", new { rol = Roles.Revisor });
                break;
            case "reactivar":
                (await admin.PutAsync(ruta + "estado", new { activo = false })).StatusCode.ShouldBe(HttpStatusCode.OK);
                // Desactivado no entra, aunque la contraseña sea correcta y el equipo estuviera recordado.
                (await LoginAsync(cliente, usuario)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
                (await cliente.GetAsync("/api/auth/me")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
                r = await admin.PutAsync(ruta + "estado", new { activo = true });
                break;
            default:
                r = await admin.PostAsync(ruta + cambio);
                break;
        }
        r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
        if (cambio == "password-temporal") password = (await r.JsonAsync()).GetProperty("passwordTemporal").GetString();

        if (cambio == "reiniciar-2fa")
        {
            // Sin 2FA entra a una sesión limitada. Al activarlo de nuevo, el recuerdo anterior no revive.
            (await PideCodigoAsync(cliente, usuario)).ShouldBeFalse();
            (await MeAsync(cliente)).GetProperty("sesionConMfa").GetBoolean().ShouldBeFalse();
            (await cliente.GetAsync("/api/viajes")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            await cliente.PostAsync("/api/auth/logout");
            await Sembrador.EnScopeAsync(_fabrica, async sp =>
            {
                var um = sp.GetRequiredService<UserManager<Usuario>>();
                return await um.SetTwoFactorEnabledAsync((await um.FindByIdAsync(usuario.Id.ToString()))!, true);
            });
        }

        (await PideCodigoAsync(cliente, usuario, password)).ShouldBeTrue();
        (await cliente.GetAsync("/api/auth/me")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await AuditoriaAsync(usuario.Id, AccionesAuditoria.SegundoFactorOmitido)).ShouldBeEmpty();
    }

    [Fact]
    public async Task OtroUsuarioEnElMismoEquipo_DebeEscribirSuCodigo()
    {
        var (cliente, _) = await EquipoRecordadoAsync();
        await cliente.PostAsync("/api/auth/logout");
        var otro = await Sembrador.CrearUsuarioAsync(_fabrica, Roles.Administrador);

        (await PideCodigoAsync(cliente, otro)).ShouldBeTrue();
        (await cliente.GetAsync("/api/auth/me")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task OlvidarEsteEquipo_VuelveAPedirElCodigo_ConservaLaSesionYQuedaAuditado()
    {
        var (cliente, usuario) = await EquipoRecordadoAsync();

        (await cliente.PostAsync("/api/auth/olvidar-equipo")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await MeAsync(cliente)).GetProperty("equipoRecordado").GetBoolean().ShouldBeFalse();
        (await AuditoriaAsync(usuario.Id, AccionesAuditoria.EquipoOlvidado)).ShouldHaveSingleItem();
        await cliente.PostAsync("/api/auth/logout");
        (await PideCodigoAsync(cliente, usuario)).ShouldBeTrue();
    }

    [Theory]
    [InlineData(30)]
    [InlineData(7)]
    public async Task VenceALosDiasConfigurados_SinRenovarseConElUso(int dias)
    {
        var reloj = new RelojFijo(DateTimeOffset.UtcNow);
        await using var original = new FabricaApi(postgres, "logistica_recordar", new() { ["Seguridad:DiasRecordarEquipo"] = dias.ToString() });
        await using var fabrica = original.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.RemoveAll<TimeProvider>();
            s.AddSingleton<TimeProvider>(reloj);
        }));
        var usuario = await Sembrador.CrearUsuarioAsync(fabrica, Roles.Consulta);
        var cliente = new ClienteApi(fabrica);
        await EntrarAsync(fabrica, cliente, usuario, recordar: true, reloj.Ahora);
        // Una copia de la cookie no depende de que el navegador la borre al vencer: decide el servidor.
        var copia = cliente.Cookies.GetCookies(ClienteApi.Base)[ConfiguracionIdentidad.NombreCookieRecordar]!.Value;

        reloj.Avanzar(TimeSpan.FromDays(dias) - TimeSpan.FromMinutes(1));
        await cliente.PedirTokenCsrfAsync(); // la sesión venció y el token iba ligado a ella; el frontend pide otro al cargar
        (await PideCodigoAsync(cliente, usuario)).ShouldBeFalse();
        (await cliente.PostAsync("/api/auth/logout")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        reloj.Avanzar(TimeSpan.FromMinutes(2));
        var conCopia = new ClienteApi(fabrica);
        conCopia.Cookies.Add(ClienteApi.Base, new Cookie(ConfiguracionIdentidad.NombreCookieRecordar, copia) { Secure = true, Path = "/" });
        (await PideCodigoAsync(conCopia, usuario)).ShouldBeTrue();
        (await PideCodigoAsync(cliente, usuario)).ShouldBeTrue();
    }

    [Theory]
    [InlineData("0")]
    [InlineData("91")]
    public void DiasFueraDeRango_LaApiNoArranca(string dias)
    {
        using var fabrica = new FabricaApi(postgres, "logistica_recordar", new() { ["Seguridad:DiasRecordarEquipo"] = dias });
        Should.Throw<Microsoft.Extensions.Options.OptionsValidationException>(() => fabrica.Server)
            .Message.ShouldContain("DiasRecordarEquipo");
    }
}
