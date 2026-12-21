namespace LogisticaBackend.Configuration;

/// <summary>Parámetros de sesión y autenticación. Sección "Seguridad".</summary>
public class SeguridadOptions
{
    public const string SectionName = "Seguridad";

    /// <summary>Cierre por inactividad (expiración deslizante de la cookie).</summary>
    public TimeSpan InactividadSesion { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>Duración máxima de una sesión desde el login, aunque haya actividad.</summary>
    public TimeSpan DuracionMaximaSesion { get; set; } = TimeSpan.FromHours(8);

    /// <summary>Cada cuánto se revalida el security stamp contra la base de datos (máximo 5 minutos).</summary>
    public TimeSpan IntervaloValidacionSesion { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Días que un equipo recordado no vuelve a pedir el código del 2FA (1 a 90). La contraseña se pide siempre.</summary>
    public int DiasRecordarEquipo { get; set; } = 30;

    /// <summary>Nombre que muestra la app autenticadora junto a la cuenta.</summary>
    public string Emisor2fa { get; set; } = "Logistica LM";

    /// <summary>Carpeta persistente de las claves de Data Protection (cifran las cookies).
    /// En Docker debe ser un volumen; si se pierde, todas las sesiones se cierran.</summary>
    public string? RutaClavesDataProtection { get; set; }

    /// <summary>Vigencia de una contraseña temporal. Pasado este tiempo el administrador debe generar otra.</summary>
    public TimeSpan VigenciaPasswordTemporal { get; set; } = TimeSpan.FromHours(24);

    /// <summary>
    /// Separación de funciones en los soportes que carga la oficina: quien cargó un soporte no puede aceptarlo
    /// (false, por defecto). Si la empresa la activa porque hay un solo administrador, aceptar lo que uno mismo
    /// cargó exige una justificación escrita, que queda en la auditoría.
    /// </summary>
    public bool PermitirAprobarLoCargado { get; set; }

    /// <summary>
    /// Días de la sesión de un conductor en la app web, deslizantes: cada uso la renueva. Es larga para que no
    /// tenga que entrar a cada rato en carretera; la oficina la revoca con "Quitar acceso".
    /// </summary>
    public int DiasSesionConductor { get; set; } = 30;

    /// <summary>Vigencia del código temporal que la oficina le da al conductor para su primer ingreso.</summary>
    public TimeSpan VigenciaCodigoConductor { get; set; } = TimeSpan.FromHours(72);

    /// <summary>Palabras que ninguna contraseña puede contener (empresa, sector). Sin tildes ni mayúsculas importan.</summary>
    public string[] PalabrasProhibidas { get; set; } =
    {
        "logistica", "movilidad", "logisticaymovilidad", "lym", "transportes",
    };
}
