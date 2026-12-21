namespace LogisticaBackend.Services;

/// <summary>
/// Autorización de tratamiento de datos (Ley 1581 de 2012) que el conductor acepta en su primer ingreso a la app.
/// El texto está en <c>Recursos/consentimiento-conductor.md</c> y es un borrador PENDIENTE DE REVISIÓN POR LA EMPRESA.
/// Al cambiarlo, suba <see cref="Version"/>: cada conductor lo vuelve a ver y a aceptar.
/// </summary>
public static class ConsentimientoConductor
{
    public const string Version = "2026-12-borrador";

    /// <summary>Código del 403 cuando falta la autorización: la app lo usa para mostrar la pantalla.</summary>
    public const string CodigoPendiente = "consentimiento_pendiente";

    private static readonly Lazy<string> Contenido = new(() =>
    {
        var ensamblado = typeof(ConsentimientoConductor).Assembly;
        var nombre = ensamblado.GetManifestResourceNames().Single(n => n.EndsWith("consentimiento-conductor.md", StringComparison.Ordinal));
        using var flujo = ensamblado.GetManifestResourceStream(nombre)!;
        using var lector = new StreamReader(flujo);
        return lector.ReadToEnd();
    });

    public static string Texto => Contenido.Value;
}
