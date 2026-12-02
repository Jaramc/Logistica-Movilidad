using LogisticaBackend.Auth;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace LogisticaBackend.E2E;

public sealed record UsuarioSembradoE2E(Guid Id, string Rol, string Email, string Nombre, string Password, string ClaveTotp,
    IReadOnlyList<string> CodigosRecuperacion);

public sealed record ConductorSembradoE2E(int Id, string Codigo, string Nombre, string Cedula, Guid EntraObjectId, string CuentaMicrosoft);

public sealed record VehiculoSembradoE2E(int Id, string Placa, string Tipo);

public sealed record SemillaE2E(
    IReadOnlyList<UsuarioSembradoE2E> Usuarios,
    IReadOnlyList<ConductorSembradoE2E> Conductores,
    IReadOnlyList<VehiculoSembradoE2E> Vehiculos,
    DateTimeOffset Ahora);

/// <summary>
/// Semilla del entorno E2E. Todo es ficticio (dominio .test, cédulas y placas inventadas). Las
/// contraseñas, las claves TOTP y los códigos de recuperación se generan en cada reinicio y solo viajan en la respuesta al
/// proceso de pruebas local; no quedan escritas en ningún archivo.
/// </summary>
public static class SembradorE2E
{
    public const string SemillaMinima = "minima";
    public const string SemillaVacia = "vacia";

    /// <summary>
    /// Varios usuarios por rol: las pruebas que vuelven a iniciar sesión usan otro en vez de esperar
    /// el siguiente código TOTP (el backend no acepta dos veces el mismo).
    /// </summary>
    private static readonly (string Rol, string Email, string Nombre)[] UsuariosMinimos =
    [
        (Roles.Administrador, "administrador1@e2e.test", "Administradora Uno E2E"),
        (Roles.Administrador, "administrador2@e2e.test", "Administrador Dos E2E"),
        (Roles.Administrador, "administrador3@e2e.test", "Administradora Tres E2E"),
        (Roles.Administrador, "administrador4@e2e.test", "Administrador Cuatro E2E"),
        (Roles.Revisor, "revisor1@e2e.test", "Revisora Uno E2E"),
        (Roles.Revisor, "revisor2@e2e.test", "Revisor Dos E2E"),
        (Roles.Revisor, "revisor3@e2e.test", "Revisora Tres E2E"),
        (Roles.Consulta, "consulta1@e2e.test", "Consulta Uno E2E"),
        (Roles.Consulta, "consulta2@e2e.test", "Consulta Dos E2E"),
    ];

    private static readonly (string Nombre, string Cedula, string Cuenta)[] ConductoresMinimos =
    [
        ("CONDUCTOR UNO E2E", "1000000001", "conductor1@e2e.test"),
        ("CONDUCTOR DOS E2E", "1000000002", "conductor2@e2e.test"),
        ("CONDUCTOR TRES E2E", "1000000003", "conductor3@e2e.test"),
    ];

    private static readonly string[] PlacasMinimas = ["EEA101", "EEA102", "EEA103"];

    public static async Task<SemillaE2E> SembrarAsync(IServiceProvider sp, string semilla, CancellationToken ct)
    {
        var reloj = sp.GetRequiredService<TimeProvider>();
        if (semilla == SemillaVacia) return new SemillaE2E([], [], [], reloj.GetUtcNow());

        var um = sp.GetRequiredService<UserManager<Usuario>>();
        var usuarios = new List<UsuarioSembradoE2E>();
        foreach (var (rol, email, nombre) in UsuariosMinimos)
        {
            usuarios.Add(await CrearUsuarioAsync(um, rol, email, nombre));
        }

        var db = sp.GetRequiredService<AppDbContext>();
        var conductores = new List<Conductor>();
        foreach (var (nombre, cedula, cuenta) in ConductoresMinimos)
        {
            var siguiente = await db.Database.SqlQuery<int>($"SELECT nextval('seq_conductores_codigo') AS \"Value\"").SingleAsync(ct);
            conductores.Add(new Conductor
            {
                Codigo = "C" + siguiente.ToString("D2", System.Globalization.CultureInfo.InvariantCulture),
                NombreCompleto = nombre,
                Cedula = cedula,
                EntraObjectId = Guid.NewGuid(),
                CuentaMicrosoft = cuenta,
                CreadoEn = reloj.GetUtcNow().UtcDateTime,
            });
        }
        var vehiculos = PlacasMinimas.Select(p => new Vehiculo { Placa = p, Tipo = "Tractomula" }).ToList();
        db.Conductores.AddRange(conductores);
        db.Vehiculos.AddRange(vehiculos);
        await db.SaveChangesAsync(ct);

        return new SemillaE2E(
            usuarios,
            conductores.Select(c => new ConductorSembradoE2E(c.Id, c.Codigo, c.NombreCompleto, c.Cedula, c.EntraObjectId!.Value, c.CuentaMicrosoft!)).ToList(),
            vehiculos.Select(v => new VehiculoSembradoE2E(v.Id, v.Placa, v.Tipo)).ToList(),
            reloj.GetUtcNow());
    }

    private static async Task<UsuarioSembradoE2E> CrearUsuarioAsync(UserManager<Usuario> um, string rol, string email, string nombre)
    {
        var usuario = new Usuario { UserName = email, Email = email, EmailConfirmed = true, NombreCompleto = nombre };
        usuario.FinalizarPasswordTemporal();
        var password = await GeneradorPassword.GenerarValidaAsync(async p =>
        {
            foreach (var validador in um.PasswordValidators)
            {
                if (!(await validador.ValidateAsync(um, usuario, p)).Succeeded) return false;
            }
            return true;
        });

        Exigir(await um.CreateAsync(usuario, password), email);
        Exigir(await um.AddToRoleAsync(usuario, rol), email);
        Exigir(await um.ResetAuthenticatorKeyAsync(usuario), email);
        var clave = await um.GetAuthenticatorKeyAsync(usuario)
            ?? throw new InvalidOperationException($"E2E: no se generó la clave TOTP de {email}.");
        Exigir(await um.SetTwoFactorEnabledAsync(usuario, true), email);
        var codigos = (await um.GenerateNewTwoFactorRecoveryCodesAsync(usuario, 10))?.ToList()
            ?? throw new InvalidOperationException($"E2E: no se generaron los códigos de recuperación de {email}.");
        return new UsuarioSembradoE2E(usuario.Id, rol, email, nombre, password, clave, codigos);
    }

    private static void Exigir(IdentityResult resultado, string email)
    {
        if (!resultado.Succeeded)
        {
            throw new InvalidOperationException($"E2E: no se pudo sembrar {email}: {string.Join(", ", resultado.Errors.Select(e => e.Code))}.");
        }
    }
}
