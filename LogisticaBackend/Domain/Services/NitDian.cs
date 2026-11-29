namespace LogisticaBackend.Domain.Services;

/// <summary>
/// Dígito de verificación (DV) del NIT, con el algoritmo módulo 11 de la DIAN: cada dígito, de
/// derecha a izquierda, se multiplica por 3, 7, 13, 17, 19, 23, 29, 37, 41, 43, 47, 53, 59, 67 y
/// 71; se suma y se toma el residuo de dividir entre 11. Si el residuo es 0 o 1, el DV es ese mismo
/// residuo; si no, es 11 − residuo.
/// </summary>
public static class NitDian
{
    private static readonly int[] Pesos = [3, 7, 13, 17, 19, 23, 29, 37, 41, 43, 47, 53, 59, 67, 71];

    /// <summary>Calcula el DV de un NIT (solo dígitos, hasta 15). Null si el NIT no es válido.</summary>
    public static int? CalcularDv(string? nit)
    {
        if (string.IsNullOrEmpty(nit) || nit.Length > Pesos.Length || !nit.All(char.IsAsciiDigit)) return null;

        var suma = 0;
        for (var i = 0; i < nit.Length; i++)
        {
            suma += (nit[nit.Length - 1 - i] - '0') * Pesos[i];
        }
        var residuo = suma % 11;
        return residuo is 0 or 1 ? residuo : 11 - residuo;
    }

    public static bool EsDvValido(string? nit, int dv) => CalcularDv(nit) == dv;

    /// <summary>
    /// Separa un NIT escrito con puntos, espacios o guion ("900.123.456-8", "900123456 8",
    /// "900123456") en sus dígitos y el DV escrito, si lo trae. Null si no hay un NIT reconocible.
    /// </summary>
    public static (string Nit, int? DvEscrito)? Separar(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto)) return null;
        var limpio = texto.Trim();

        var guion = limpio.LastIndexOf('-');
        string cuerpo = guion > 0 ? limpio[..guion] : limpio;
        int? dv = guion > 0 && limpio[(guion + 1)..].Trim() is { Length: 1 } d && char.IsAsciiDigit(d[0]) ? d[0] - '0' : null;

        var digitos = new string(cuerpo.Where(char.IsAsciiDigit).ToArray());
        if (digitos.Length is < 5 or > 15) return null;
        if (guion > 0 && dv is null) return null; // algo después del guion que no es un DV
        return (digitos, dv);
    }
}
