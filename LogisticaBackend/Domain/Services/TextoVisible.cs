namespace LogisticaBackend.Domain.Services;

/// <summary>
/// Espacios que no se ven. <c>string.Trim</c> y <c>NotEmpty</c> solo conocen los espacios de Unicode
/// (incluidos U+00A0 y U+3000), pero no los de ancho cero ni el relleno de hangul: un origen hecho solo
/// de U+200B pasaba y en el panel se veía vacío (H28).
/// </summary>
public static class TextoVisible
{
    public static bool EsInvisible(char c) =>
        char.IsWhiteSpace(c) || char.IsControl(c) || c is
            '\u200B' or '\u200C' or '\u200D' or '\u2060' or '\uFEFF' // ancho cero, unión de palabras y BOM
            or '\u180E' or '\u115F' or '\u1160' or '\u3164' or '\uFFA0'; // separador mongol y rellenos de hangul

    /// <summary>Quita los caracteres invisibles de los extremos; null si no queda nada.</summary>
    public static string? Recortar(string? texto)
    {
        if (texto is null) return null;
        var inicio = 0;
        var fin = texto.Length - 1;
        while (inicio <= fin && EsInvisible(texto[inicio])) inicio++;
        while (fin >= inicio && EsInvisible(texto[fin])) fin--;
        return inicio > fin ? null : texto[inicio..(fin + 1)];
    }

    public static bool TieneContenido(string? texto) => texto is not null && texto.Any(c => !EsInvisible(c));
}
