namespace LogisticaBackend.Services.Movi;

public static class RegistroMovi
{
    public static IServiceCollection AddMovi(this IServiceCollection servicios, IConfiguration configuracion)
    {
        servicios.Configure<MoviOptions>(configuracion.GetSection(MoviOptions.SectionName));
        servicios.Configure<ClaudeOptions>(configuracion.GetSection(ClaudeOptions.SectionName));
        servicios.Configure<GeminiOptions>(configuracion.GetSection(GeminiOptions.SectionName));
        servicios.AddMemoryCache();
        servicios.AddHttpClient(GeminiModeloMovi.NombreCliente);
        servicios.AddHttpClient(ConsultaRues.NombreCliente, c =>
        {
            c.BaseAddress = new Uri("https://www.datos.gov.co/");
            c.Timeout = TimeSpan.FromSeconds(10);
            c.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        });
        // Movi:Proveedor = "gemini" usa Gemini; cualquier otro valor (o ninguno), Claude.
        var proveedor = configuracion[$"{MoviOptions.SectionName}:{nameof(MoviOptions.Proveedor)}"];
        if (string.Equals(proveedor?.Trim(), "gemini", StringComparison.OrdinalIgnoreCase))
            servicios.AddSingleton<IModeloMovi, GeminiModeloMovi>();
        else
            servicios.AddSingleton<IModeloMovi, ClaudeModeloMovi>();
        servicios.AddSingleton<CupoMovi>();
        servicios.AddSingleton<IConsultaRues, ConsultaRues>();
        servicios.AddSingleton<AlmacenTarjetasMovi>();
        servicios.AddScoped<InvocadorControladores>();
        servicios.AddScoped<HerramientasMovi>();
        servicios.AddScoped<MoviService>();
        return servicios;
    }
}
