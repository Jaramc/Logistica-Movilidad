using System.Reflection;
using PdfSharp.Fonts;

namespace LogisticaBackend.Services.Expedientes;

/// <summary>
/// Fuentes del PDF incrustadas en el ensamblado (Liberation Sans, SIL OFL 1.1). Cualquier familia que
/// pida MigraDoc se resuelve a Liberation Sans: el PDF sale igual en la Mac y en el contenedor Linux,
/// que no tiene fuentes instaladas.
/// </summary>
public sealed class FuentesExpediente : IFontResolver
{
    public const string Familia = "Liberation Sans";
    private const string Regular = "LiberationSans-Regular";
    private const string Negrita = "LiberationSans-Bold";

    private static readonly Lock Candado = new();

    /// <summary>PDFsharp solo acepta un resolvedor por proceso: se registra una vez.</summary>
    public static void Registrar()
    {
        lock (Candado)
        {
            if (GlobalFontSettings.FontResolver is FuentesExpediente) return;
            GlobalFontSettings.FontResolver = new FuentesExpediente();
        }
    }

    public FontResolverInfo ResolveTypeface(string familyName, bool bold, bool italic) =>
        new(bold ? Negrita : Regular);

    public byte[] GetFont(string faceName)
    {
        var recurso = $"LogisticaBackend.Recursos.Fuentes.{faceName}.ttf";
        using var flujo = Assembly.GetExecutingAssembly().GetManifestResourceStream(recurso)
            ?? throw new InvalidOperationException($"Falta la fuente incrustada {recurso}.");
        using var memoria = new MemoryStream();
        flujo.CopyTo(memoria);
        return memoria.ToArray();
    }
}
