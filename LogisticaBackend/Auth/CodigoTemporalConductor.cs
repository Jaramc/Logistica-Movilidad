using System.Security.Cryptography;

namespace LogisticaBackend.Auth;

/// <summary>
/// Código de primer ingreso que la oficina le dicta al conductor. 8 caracteres sin los que se confunden al leerlos
/// o dictarlos por teléfono (0/O, 1/I/l, 5/S, 2/Z, 8/B). Se guarda solo como hash (el de la contraseña de Identity), se
/// muestra una sola vez, sirve una vez y vence (<see cref="Configuration.SeguridadOptions.VigenciaCodigoConductor"/>).
/// </summary>
public static class CodigoTemporalConductor
{
    public const int Largo = 8;
    public const string Alfabeto = "ACDEFGHJKMNPQRTUVWXY34679";

    public static string Generar() => RandomNumberGenerator.GetString(Alfabeto, Largo);

    /// <summary>Sin espacios ni guiones y en mayúsculas: el conductor puede escribirlo como quiera.</summary>
    public static string Normalizar(string texto) =>
        new string(texto.Where(c => !char.IsWhiteSpace(c) && c != '-').ToArray()).ToUpperInvariant();

    public static bool PareceCodigo(string texto) =>
        Normalizar(texto) is { Length: Largo } n && n.All(c => Alfabeto.Contains(c, StringComparison.Ordinal));
}
