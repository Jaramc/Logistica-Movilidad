using System.Net;
using LogisticaBackend.Auth;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Tests.Integracion.Infraestructura;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace LogisticaBackend.Tests.Integracion;

/// <summary>
/// H08 y H09. Con el intervalo de validación de producción (5 min): así solo la tabla de sesiones, y no el
/// security stamp, puede cerrar la sesión en la siguiente petición.
/// </summary>
[Collection(ColeccionIntegracion.Nombre)]
public class SesionesRevocablesTests(PostgresFixture postgres)
{
    private readonly FabricaApi _fabrica = Fabricas.SesionesComoProduccion(postgres);

    private async Task<ClienteApi> OtraSesionAsync(UsuarioPrueba usuario)
    {
        // El TOTP no se puede reutilizar: se olvida el último paso aceptado.
        await Sembrador.EnScopeAsync(_fabrica, sp => sp.GetRequiredService<AppDbContext>().UserTokens
            .Where(t => t.UserId == usuario.Id && t.Name == TotpSinReutilizacionProvider.NombreUltimoPaso).ExecuteDeleteAsync());
        var cliente = new ClienteApi(_fabrica);
        await cliente.IniciarSesionAsync(usuario.Email, usuario.Password, usuario.ClaveTotp);
        return cliente;
    }

    private ClienteApi Copiar(ClienteApi original)
    {
        var copia = new ClienteApi(_fabrica);
        copia.Cookies.Add(original.Cookies.GetCookies(ClienteApi.Base));
        return copia;
    }

    private static async Task DebeResponderAsync(ClienteApi cliente, HttpStatusCode estado) =>
        (await cliente.GetAsync("/api/auth/me")).StatusCode.ShouldBe(estado);

    [Fact]
    public async Task CerrarSesion_InvalidaLaCookieCopiada_YNoLasOtrasSesiones()
    {
        var (cliente, usuario) = await Sembrador.SesionAsync(_fabrica, Roles.Consulta);
        var otra = await OtraSesionAsync(usuario);
        var copia = Copiar(cliente);
        await DebeResponderAsync(copia, HttpStatusCode.OK); // queda en la caché

        (await cliente.PostAsync("/api/auth/logout")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        await DebeResponderAsync(copia, HttpStatusCode.Unauthorized);
        await DebeResponderAsync(otra, HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("desactivar")]
    [InlineData("rol")]
    [InlineData("reiniciar-2fa")]
    [InlineData("password-temporal")]
    public async Task CambiosDelAdministrador_CierranTodasSusSesionesYa_YNoLasDeOtros(string cambio)
    {
        var (victima, usuario) = await Sembrador.SesionAsync(_fabrica, Roles.Consulta);
        var segunda = await OtraSesionAsync(usuario);
        var (ajena, _) = await Sembrador.SesionAsync(_fabrica, Roles.Consulta);
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        foreach (var c in new[] { victima, segunda, ajena }) await DebeResponderAsync(c, HttpStatusCode.OK);
        var selloAntes = await SelloAsync(usuario.Id);

        var ruta = $"/api/usuarios/{usuario.Id}/";
        var r = cambio switch
        {
            "desactivar" => await admin.PutAsync(ruta + "estado", new { activo = false }),
            "rol" => await admin.PutAsync(ruta + "rol", new { rol = Roles.Revisor }),
            _ => await admin.PostAsync(ruta + cambio),
        };
        r.StatusCode.ShouldBe(HttpStatusCode.OK);

        await DebeResponderAsync(victima, HttpStatusCode.Unauthorized);
        await DebeResponderAsync(segunda, HttpStatusCode.Unauthorized);
        await DebeResponderAsync(ajena, HttpStatusCode.OK);
        await DebeResponderAsync(admin, HttpStatusCode.OK);
        (await SelloAsync(usuario.Id)).ShouldNotBe(selloAntes);
    }

    private Task<string?> SelloAsync(Guid id) => Sembrador.EnScopeAsync(_fabrica, sp =>
        sp.GetRequiredService<AppDbContext>().Users.Where(u => u.Id == id).Select(u => u.SecurityStamp).SingleAsync());

    [Fact]
    public async Task CambiarPassword_CierraLasOtrasSesiones_YConservaLaActual()
    {
        var (actual, usuario) = await Sembrador.SesionAsync(_fabrica, Roles.Consulta);
        var otra = await OtraSesionAsync(usuario);
        var (ajena, _) = await Sembrador.SesionAsync(_fabrica, Roles.Consulta);
        await DebeResponderAsync(otra, HttpStatusCode.OK);

        (await actual.PostAsync("/api/auth/cambiar-password",
            new { passwordActual = usuario.Password, passwordNueva = "Zx9" + Guid.NewGuid().ToString("N") })).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        await DebeResponderAsync(actual, HttpStatusCode.OK);
        (await actual.GetAsync("/api/viajes")).StatusCode.ShouldBe(HttpStatusCode.OK); // conserva el segundo factor
        await DebeResponderAsync(otra, HttpStatusCode.Unauthorized);
        await DebeResponderAsync(ajena, HttpStatusCode.OK);
    }

    [Fact]
    public async Task EntrarDeNuevoEnElMismoNavegador_CierraLaSesionAnterior()
    {
        var (cliente, _) = await Sembrador.SesionAsync(_fabrica, Roles.Consulta);
        var copia = Copiar(cliente);
        var otro = await Sembrador.CrearUsuarioAsync(_fabrica, Roles.Consulta);

        await cliente.IniciarSesionAsync(otro.Email, otro.Password, otro.ClaveTotp);

        await DebeResponderAsync(cliente, HttpStatusCode.OK);
        await DebeResponderAsync(copia, HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Administrador_VeYCierraSesiones_ConAuditoria()
    {
        var (victima, usuario) = await Sembrador.SesionAsync(_fabrica, Roles.Consulta);
        var segunda = await OtraSesionAsync(usuario);
        var (admin, yo) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        var otraMia = await OtraSesionAsync(yo);
        var ruta = $"/api/usuarios/{usuario.Id}/sesiones";
        (await victima.GetAsync(ruta)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var lista = await (await admin.GetAsync(ruta)).JsonAsync();
        lista.GetArrayLength().ShouldBe(2);
        lista.EnumerateArray().ShouldAllBe(s => !s.GetProperty("esActual").GetBoolean());
        var id = await Sembrador.EnScopeAsync(_fabrica, sp => sp.GetRequiredService<AppDbContext>().SesionesUsuario
            .Where(s => s.UsuarioId == usuario.Id).OrderBy(s => s.CreadaEn).Select(s => s.Id).FirstAsync());

        // Con el usuario equivocado en la ruta no se cierra nada.
        (await admin.PostAsync($"/api/usuarios/{yo.Id}/sesiones/{id}/cerrar")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        await DebeResponderAsync(victima, HttpStatusCode.OK);

        (await admin.PostAsync($"{ruta}/{id}/cerrar")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await DebeResponderAsync(victima, HttpStatusCode.Unauthorized);
        await DebeResponderAsync(segunda, HttpStatusCode.OK);
        (await admin.PostAsync($"{ruta}/{id}/cerrar")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        (await admin.PostAsync($"{ruta}/cerrar")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await DebeResponderAsync(segunda, HttpStatusCode.Unauthorized);

        // Las propias: cierra las demás y conserva la actual.
        (await admin.PostAsync($"/api/usuarios/{yo.Id}/sesiones/cerrar")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await DebeResponderAsync(otraMia, HttpStatusCode.Unauthorized);
        var mias = await (await admin.GetAsync($"/api/usuarios/{yo.Id}/sesiones")).JsonAsync();
        mias.EnumerateArray().Single().GetProperty("esActual").GetBoolean().ShouldBeTrue();

        var eventos = await Sembrador.EnScopeAsync(_fabrica, sp => sp.GetRequiredService<AppDbContext>().Auditoria
            .CountAsync(a => a.Accion == "SesionesCerradas" && a.UsuarioId == yo.Id));
        eventos.ShouldBe(3);
    }

    [Fact]
    public async Task Limpieza_BorraSoloLasRevocadasOVencidasDeMasDe30Dias()
    {
        var usuario = await Sembrador.CrearUsuarioAsync(_fabrica, Roles.Consulta);
        var ahora = DateTime.UtcNow;
        SesionUsuario Nueva(double diasCreada, double? diasRevocada) => new()
        {
            Id = Guid.NewGuid(), UsuarioId = usuario.Id, CreadaEn = ahora.AddDays(-diasCreada), UltimoUsoEn = ahora.AddDays(-diasCreada),
            RevocadaEn = diasRevocada is { } d ? ahora.AddDays(-d) : null,
        };
        SesionUsuario[] quedan = [Nueva(0, null), Nueva(29, null), Nueva(29.5, 29)];
        SesionUsuario[] seBorran = [Nueva(31, null), Nueva(30.2, 30.1)];

        var restantes = await Sembrador.EnScopeAsync(_fabrica, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            db.SesionesUsuario.AddRange([.. quedan, .. seBorran]);
            await db.SaveChangesAsync();
            await sp.GetRequiredService<SesionesUsuario>().LimpiarAntiguasAsync(default);
            return await db.SesionesUsuario.AsNoTracking().Where(s => s.UsuarioId == usuario.Id).Select(s => s.Id).ToListAsync();
        });

        restantes.ShouldBe(quedan.Select(s => s.Id), ignoreOrder: true);
    }

    [Fact]
    public void Cache_NoGuardaLoLeidoAntesDeUnaRevocacion()
    {
        var cache = new CacheSesiones();
        var id = Guid.NewGuid();
        var version = cache.Version;
        cache.Limpiar(); // alguien revoca mientras la otra petición consultaba la base
        cache.Guardar(id, version);
        cache.EstaVigente(id).ShouldBeFalse();

        cache.Guardar(id, cache.Version);
        cache.EstaVigente(id).ShouldBeTrue();
        cache.Limpiar();
        cache.EstaVigente(id).ShouldBeFalse();
    }

    [Theory]
    [InlineData("203.0.113.77", "203.0.113.x")]
    [InlineData("::ffff:203.0.113.77", "203.0.113.x")]
    [InlineData("2001:db8:1:2:3:4:5:6", "2001:db8:1::/48")]
    public void Ip_SeAbrevia(string ip, string esperada) => SesionesUsuario.AbreviarIp(IPAddress.Parse(ip)).ShouldBe(esperada);

    [Theory]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/140.0 Safari/537.36 Edg/140.0", "Edge en Windows")]
    [InlineData("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 Version/18.0 Safari/605.1.15", "Safari en macOS")]
    [InlineData("Mozilla/5.0 (Linux; Android 15) AppleWebKit/537.36 Chrome/140.0 Mobile Safari/537.36", "Chrome en Android")]
    [InlineData("<script>alert(1)</script>", "Otro navegador")]
    [InlineData("", "Otro navegador")]
    public void Agente_SeAbrevia_YNuncaGuardaElTextoRecibido(string agente, string esperado) =>
        SesionesUsuario.AbreviarAgente(agente).ShouldBe(esperado);
}
