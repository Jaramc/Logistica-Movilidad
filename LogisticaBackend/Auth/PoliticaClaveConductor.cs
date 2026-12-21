using LogisticaBackend.Configuration;
using Microsoft.Extensions.Options;

namespace LogisticaBackend.Auth;

/// <summary>
/// Clave de un conductor en la app web. Más corta que la del panel (no hay 2FA y la escribe en el celular), pero
/// sin lo más fácil de adivinar:
/// <list type="bullet">
/// <item>mínimo <see cref="LargoMinimo"/> caracteres;</item>
/// <item>sin la cédula;</item>
/// <item>sin más de <see cref="DigitosSeguidosMaximos"/> dígitos seguidos (un celular, una fecha, "11111");</item>
/// <item>que no sea una palabra común ni una palabra prohibida, con la misma lista del panel (<see cref="PasswordProhibidaValidator"/>);</item>
/// <item>sin su nombre ni sus apellidos.</item>
/// </list>
/// Los mensajes son para alguien poco técnico: dicen qué cambiar, no qué regla falló.
/// </summary>
public sealed class PoliticaClaveConductor(IOptions<SeguridadOptions> opciones)
{
    public const int LargoMinimo = 8;
    public const int LargoMaximo = 64;
    public const int DigitosSeguidosMaximos = 4;

    public const string MensajeCorta = "La clave debe tener al menos 8 caracteres.";
    public const string MensajeLarga = "La clave puede tener hasta 64 caracteres.";
    public const string MensajeCedula = "La clave no puede llevar tu cédula.";
    public const string MensajeDigitos = "La clave no puede tener más de 4 números seguidos. Mezcla letras y números.";
    public const string MensajeComun = "Esa clave es muy fácil de adivinar. Usa una palabra que solo tú conozcas, con letras y números.";
    public const string MensajeNombre = "La clave no puede llevar tu nombre ni tus apellidos.";

    private readonly string[] _prohibidas = opciones.Value.PalabrasProhibidas
        .Select(PasswordProhibidaValidator.Normalizar).Where(p => p.Length >= 3).ToArray();

    /// <summary>Lo que hay que cambiar. Vacío: la clave sirve.</summary>
    public IReadOnlyList<string> Problemas(string? clave, string cedula, string nombreCompleto)
    {
        var problemas = new List<string>();
        clave ??= string.Empty;
        if (clave.Length < LargoMinimo) problemas.Add(MensajeCorta);
        if (clave.Length > LargoMaximo) problemas.Add(MensajeLarga);
        if (cedula.Length >= 5 && clave.Contains(cedula, StringComparison.Ordinal)) problemas.Add(MensajeCedula);
        if (MasDigitosSeguidosQue(clave, DigitosSeguidosMaximos)) problemas.Add(MensajeDigitos);

        var bases = new[] { PasswordProhibidaValidator.SoloLetras(clave), PasswordProhibidaValidator.Normalizar(clave) }.Distinct().ToArray();
        if (clave.Length >= LargoMinimo && bases.Any(b => b.Length < 3 || PasswordProhibidaValidator.Comunes.Contains(b)
                || PasswordProhibidaValidator.EsRepeticion(b) || _prohibidas.Any(p => b.Contains(p, StringComparison.Ordinal))))
        {
            problemas.Add(MensajeComun);
        }
        var partesNombre = nombreCompleto.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(PasswordProhibidaValidator.SoloLetras).Where(p => p.Length >= 4);
        if (partesNombre.Any(p => bases.Any(b => b.Contains(p, StringComparison.Ordinal)))) problemas.Add(MensajeNombre);
        return problemas.Distinct().ToList();
    }

    public static bool MasDigitosSeguidosQue(string texto, int maximo)
    {
        var seguidos = 0;
        foreach (var c in texto)
        {
            seguidos = char.IsAsciiDigit(c) ? seguidos + 1 : 0;
            if (seguidos > maximo) return true;
        }
        return false;
    }
}
