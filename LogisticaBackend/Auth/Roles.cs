namespace LogisticaBackend.Auth;

/// <summary>
/// Roles del sistema. <see cref="Todos"/> son los del panel: los que un Administrador puede asignar a una persona
/// de la oficina. <see cref="Conductor"/> es aparte: lo tiene solo el usuario que el panel crea para que un
/// conductor entre a su app web, con su propia cookie y sus propias políticas (ver <see cref="Politicas"/>).
/// </summary>
public static class Roles
{
    public const string Administrador = "Administrador";
    public const string Revisor = "Revisor";
    public const string Consulta = "Consulta";

    /// <summary>Conductor en la app web. Nunca cumple una política del panel.</summary>
    public const string Conductor = "Conductor";

    /// <summary>Roles del panel. Un usuario del panel tiene uno de estos y nunca <see cref="Conductor"/>.</summary>
    public static readonly IReadOnlyList<string> Todos = new[] { Administrador, Revisor, Consulta };

    /// <summary>Los que el inicializador crea en la base de datos.</summary>
    public static readonly IReadOnlyList<string> EnBaseDatos = new[] { Administrador, Revisor, Consulta, Conductor };

    /// <summary>¿Es un rol del panel? El de conductor no se asigna desde Usuarios.</summary>
    public static bool EsValido(string? rol) => rol is not null && Todos.Contains(rol);
}
