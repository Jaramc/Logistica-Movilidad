namespace LogisticaBackend.Services.Movi;

public static class RegistroMovi
{
    public static IServiceCollection AddMovi(this IServiceCollection servicios, IConfiguration configuracion)
    {
        servicios.Configure<GeminiOptions>(configuracion.GetSection(GeminiOptions.SectionName));
        servicios.AddMemoryCache();
        servicios.AddHttpClient(GeminiModeloMovi.NombreCliente);
        servicios.AddHttpClient(ConsultaRues.NombreCliente, c =>
        {
            c.BaseAddress = new Uri("https://www.datos.gov.co/");
            c.Timeout = TimeSpan.FromSeconds(10);
            c.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        });
        servicios.AddSingleton<IModeloMovi, GeminiModeloMovi>();
        servicios.AddSingleton<IConsultaRues, ConsultaRues>();
        servicios.AddSingleton<AlmacenTarjetasMovi>();
        servicios.AddScoped<InvocadorControladores>();
        servicios.AddScoped<HerramientasMovi>();
        servicios.AddScoped<MoviService>();
        return servicios;
    }
}
