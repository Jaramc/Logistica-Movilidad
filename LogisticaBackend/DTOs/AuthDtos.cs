namespace LogisticaBackend.DTOs;

public sealed record LoginDto(string Email, string Password);

/// <summary>Código TOTP de 6 dígitos o código de recuperación.</summary>
public sealed record CodigoDto(string Codigo);

/// <summary>Código de la app autenticadora. Con <see cref="RecordarEquipo"/>, este navegador no lo vuelve a pedir por unos días.</summary>
public sealed record Login2faDto(string Codigo, bool RecordarEquipo = false);

public sealed record CambiarPasswordDto(string PasswordActual, string PasswordNueva);

/// <summary>
/// Resultado del primer paso del login. Si <see cref="Requiere2fa"/> es true, el cliente
/// debe llamar a login-2fa o login-recuperacion. Si no, la sesión quedó abierta pero
/// limitada hasta configurar el 2FA (y cambiar la contraseña si aplica), o completa si el equipo está recordado.
/// <see cref="DiasRecordarEquipo"/> es el plazo que muestra la casilla de la pantalla del código.
/// </summary>
public sealed record LoginRespuestaDto(bool Requiere2fa, int DiasRecordarEquipo);

public sealed record UsuarioActualDto(
    Guid Id,
    string Email,
    string NombreCompleto,
    IReadOnlyList<string> Roles,
    bool Tiene2fa,
    bool SesionConMfa,
    bool DebeCambiarPassword,
    bool EquipoRecordado,
    string? Foto);

public sealed record Configurar2faRespuestaDto(string Clave, string UriOtpauth);

/// <summary>Confirma quién pide códigos nuevos: la contraseña o un código TOTP vigente, uno de los dos.</summary>
public sealed record RegenerarCodigosDto(string? Password, string? Codigo);

public sealed record CodigosRecuperacionDto(IReadOnlyList<string> Codigos);
