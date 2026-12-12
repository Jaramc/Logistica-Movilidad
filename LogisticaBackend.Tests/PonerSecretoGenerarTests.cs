using System.Diagnostics;
using System.Text.RegularExpressions;
using LogisticaBackend.Auth;
using LogisticaBackend.Configuration;
using LogisticaBackend.Domain.Entities;
using Microsoft.Extensions.Options;
using Shouldly;

namespace LogisticaBackend.Tests;

/// <summary>
/// infra/produccion/poner-secreto.sh --generar contra el validador real: la contraseña que genera el script tiene que
/// servirle a la API. Es un script de Linux (el CI y el servidor); en Windows la prueba no hace nada.
/// </summary>
public sealed class PonerSecretoGenerarTests : IDisposable
{
    private readonly string _secretos = Directory.CreateTempSubdirectory("lm-secretos-").FullName;

    public void Dispose() => Directory.Delete(_secretos, recursive: true);

    private static string RutaScript()
    {
        var raiz = new DirectoryInfo(AppContext.BaseDirectory);
        while (raiz is not null && !File.Exists(Path.Combine(raiz.FullName, "docker-compose.yml"))) raiz = raiz.Parent;
        return Path.Combine(raiz.ShouldNotBeNull().FullName, "infra", "produccion", "poner-secreto.sh");
    }

    private (int Codigo, string Salida, string Error) Correr(params string[] argumentos)
    {
        var inicio = new ProcessStartInfo("bash") { RedirectStandardOutput = true, RedirectStandardError = true };
        inicio.ArgumentList.Add(RutaScript());
        foreach (var a in argumentos) inicio.ArgumentList.Add(a);
        inicio.Environment["SECRETOS_DIR"] = _secretos;
        using var proceso = Process.Start(inicio)!;
        var error = proceso.StandardError.ReadToEndAsync();
        var salida = proceso.StandardOutput.ReadToEnd();
        proceso.WaitForExit();
        return (proceso.ExitCode, salida, error.Result);
    }

    [Fact]
    public async Task Generar_GuardaUnaPasswordValida_YLaMuestraUnaSolaVez()
    {
        if (OperatingSystem.IsWindows()) return;

        var validador = new PasswordProhibidaValidator(Options.Create(new SeguridadOptions()));
        var admin = new Usuario { Email = "admin@inicial.test", NombreCompleto = "Administrador inicial" };
        var vistas = new HashSet<string>();
        for (var i = 0; i < 50; i++)
        {
            var (codigo, salida, error) = Correr("admin_inicial_password", "--generar");
            codigo.ShouldBe(0, error);

            var guardada = File.ReadAllText(Path.Combine(_secretos, "admin_inicial_password"));
            guardada.ShouldMatch("^[A-Za-z0-9]{20}$"); // sin salto de línea
            guardada.Distinct().Count().ShouldBeGreaterThanOrEqualTo(5); // RequiredUniqueChars
            (await validador.ValidateAsync(null!, admin, guardada)).Succeeded.ShouldBeTrue();
            vistas.Add(guardada).ShouldBeTrue("se repitió una contraseña");

            Regex.Count(salida, guardada).ShouldBe(1);
            salida.ShouldContain("CÓPIELA AHORA");
            error.ShouldNotContain(guardada);
        }
    }

    [Fact]
    public void Generar_ConOtroSecreto_SeNiegaYNoCambiaNada()
    {
        if (OperatingSystem.IsWindows()) return;

        var archivo = Path.Combine(_secretos, "azure_api_key");
        File.WriteAllText(archivo, "valor-anterior");

        var (codigo, _, error) = Correr("azure_api_key", "--generar");

        codigo.ShouldBe(2);
        error.ShouldContain("solo para admin_inicial_password");
        File.ReadAllText(archivo).ShouldBe("valor-anterior");
        Directory.GetFiles(_secretos).ShouldHaveSingleItem();
    }
}
