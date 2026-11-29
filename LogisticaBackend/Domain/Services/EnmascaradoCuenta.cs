namespace LogisticaBackend.Domain.Services;

/// <summary>
/// Enmascara una cuenta de Microsoft (UPN) para los roles que no son Administrador:
/// deja la primera letra y el dominio ("conductor1@ejemplo.com" → "c•••••••••@ejemplo.com").
/// </summary>
public static class EnmascaradoCuenta
{
    private const char Punto = '•';

    public static string Aplicar(string cuenta)
    {
        var arroba = cuenta.IndexOf('@');
        var local = arroba < 0 ? cuenta : cuenta[..arroba];
        var dominio = arroba < 0 ? string.Empty : cuenta[arroba..];

        var visible = local.Length <= 1
            ? new string(Punto, Math.Max(local.Length, 1))
            : local[0] + new string(Punto, local.Length - 1);
        return visible + dominio;
    }
}
