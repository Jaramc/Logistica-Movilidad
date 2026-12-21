using System.Collections.Concurrent;

namespace LogisticaBackend.Tests.Integracion.Infraestructura;

/// <summary>
/// Una fábrica (y una base de datos migrada) por nombre, reutilizada por las pruebas de la
/// colección. Las pruebas de la colección corren en serie, así que compartirla es seguro: cada
/// prueba crea sus propios usuarios con correos únicos.
/// </summary>
public static class Fabricas
{
    private static readonly ConcurrentDictionary<string, FabricaApi> Cache = new();

    public static FabricaApi Principal(PostgresFixture postgres) =>
        Cache.GetOrAdd("principal", _ => Crear(postgres, "logistica_principal"));

    /// <summary>Límites de peticiones reales (los de producción) para probar el 429.</summary>
    public static FabricaApi ConLimitesReales(PostgresFixture postgres) =>
        Cache.GetOrAdd("limites", _ => Crear(postgres, "logistica_limites", new()
        {
            ["LimitePeticiones:LoginPorIp"] = "5",
            ["LimitePeticiones:LoginPorUsuario"] = "5",
        }));

    /// <summary>Límites de producción para la cuenta y las exportaciones, con el login holgado: así iniciar
    /// sesión no compite con la prueba del 429 de login.</summary>
    public static FabricaApi ConLimitesDeCuentaYExportacion(PostgresFixture postgres) =>
        Cache.GetOrAdd("limites-cuenta", _ => Crear(postgres, "logistica_limites_cuenta", new()
        {
            ["LimitePeticiones:CuentaPorUsuario"] = "5",
            ["LimitePeticiones:ExportacionPorUsuario"] = "10",
        }));

    /// <summary>Base y falso de SharePoint propios para las pruebas de sincronización (bloques 5 a 9).</summary>
    public static FabricaApi SharePoint(PostgresFixture postgres) =>
        Cache.GetOrAdd("sharepoint", _ => Crear(postgres, "logistica_sharepoint"));

    /// <summary>Base propia para la app web de los conductores (acceso, sesión y API).</summary>
    public static FabricaApi Conductores(PostgresFixture postgres) =>
        Cache.GetOrAdd("conductores", _ => Crear(postgres, "logistica_conductores"));

    /// <summary>Intervalo de validación del security stamp de producción (5 min), para las sesiones revocables.</summary>
    public static FabricaApi SesionesComoProduccion(PostgresFixture postgres) =>
        Cache.GetOrAdd("sesiones", _ => Crear(postgres, "logistica_sesiones", new() { ["Seguridad:IntervaloValidacionSesion"] = "00:05:00" }));

    private static FabricaApi Crear(PostgresFixture postgres, string baseDeDatos, Dictionary<string, string?>? ajustes = null)
    {
        var fabrica = new FabricaApi(postgres, baseDeDatos, ajustes);
        _ = fabrica.Server; // arranca la app: migra la base y crea los roles
        return fabrica;
    }
}
