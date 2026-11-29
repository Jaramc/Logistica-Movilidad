using Microsoft.Extensions.Options;

namespace LogisticaBackend.Configuration;

/// <summary>
/// En Production la app no arranca si Azure Document Intelligence no está configurado o tiene
/// valores de ejemplo (igual que con el almacén). Fuera de Production se permite arrancar sin
/// Azure: el OCR de planillas responde 502 y los soportes quedan leídos sin lectura.
/// </summary>
public sealed class ValidadorAzureOcrOptions(IHostEnvironment entorno) : IValidateOptions<AzureOcrOptions>
{
    public ValidateOptionsResult Validate(string? name, AzureOcrOptions opciones)
    {
        try
        {
            ValidadorConfiguracion.ValidarAzure(opciones, entorno);
            return ValidateOptionsResult.Success;
        }
        catch (InvalidOperationException ex)
        {
            return ValidateOptionsResult.Fail(ex.Message);
        }
    }
}

public static class RegistroAzureOcr
{
    /// <summary>Opciones de Azure (sección AzureDocumentIntelligence) validadas al arrancar.</summary>
    public static IServiceCollection AddOpcionesAzureOcr(this IServiceCollection servicios, IConfiguration configuracion)
    {
        servicios.AddSingleton<IValidateOptions<AzureOcrOptions>, ValidadorAzureOcrOptions>();
        servicios.AddOptions<AzureOcrOptions>()
            .Bind(configuracion.GetSection(AzureOcrOptions.SectionName))
            .ValidateOnStart();
        return servicios;
    }
}
