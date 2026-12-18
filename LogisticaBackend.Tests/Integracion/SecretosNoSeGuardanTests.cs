using LogisticaBackend.Auth;
using LogisticaBackend.Data;
using LogisticaBackend.Tests.Integracion.Infraestructura;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace LogisticaBackend.Tests.Integracion;

/// <summary>
/// Auditoría de seguridad: en la base solo queda el hash de Identity. Ni la contraseña correcta, ni una
/// equivocada, ni la nueva aparecen en la tabla de usuarios, en la auditoría ni en el log.
/// </summary>
[Collection(ColeccionIntegracion.Nombre)]
public class SecretosNoSeGuardanTests
{
    private readonly FabricaApi _fabrica;

    public SecretosNoSeGuardanTests(PostgresFixture postgres) => _fabrica = Fabricas.Principal(postgres);

    [Fact]
    public async Task Contrasenas_SoloComoHash_NuncaEnAuditoriaNiEnLogs()
    {
        var usuario = await Sembrador.CrearUsuarioAsync(_fabrica, Roles.Consulta);
        const string equivocada = "Equivocada-Marcador-7Q2X-2026";
        const string nueva = "Nueva-Marcador-9K4Z-2026!";

        using (var anonimo = new ClienteApi(_fabrica))
        {
            await anonimo.PedirTokenCsrfAsync();
            await anonimo.PostAsync("/api/auth/login", new { email = usuario.Email, password = equivocada });
        }

        using (var cliente = new ClienteApi(_fabrica))
        {
            await cliente.IniciarSesionAsync(usuario.Email, usuario.Password, usuario.ClaveTotp);
            await cliente.PostAsync("/api/auth/cambiar-password", new { passwordActual = equivocada, passwordNueva = nueva });
            (await cliente.PostAsync("/api/auth/cambiar-password", new { passwordActual = usuario.Password, passwordNueva = nueva }))
                .StatusCode.ShouldBe(System.Net.HttpStatusCode.NoContent);
        }

        var (hash, filas) = await Sembrador.EnScopeAsync(_fabrica, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var hash = await db.Users.Where(u => u.Id == usuario.Id).Select(u => u.PasswordHash).SingleAsync();
            var filas = await db.Database.SqlQueryRaw<string>(
                "SELECT row_to_json(a)::text AS \"Value\" FROM auditoria a WHERE a.usuario_id = {0}", usuario.Id).ToListAsync();
            return (hash, filas);
        });

        // Formato v3 de Identity (PBKDF2 con sal): empieza por 0x01, que en base64 es "AQAAAA".
        hash.ShouldNotBeNull();
        hash.ShouldStartWith("AQAAAA");
        filas.ShouldNotBeEmpty();

        foreach (var secreto in new[] { usuario.Password, equivocada, nueva })
        {
            hash.ShouldNotContain(secreto);
            filas.ShouldAllBe(f => !f.Contains(secreto));
            _fabrica.Logs.Mensajes.ShouldAllBe(m => !m.Contains(secreto));
        }
    }
}
