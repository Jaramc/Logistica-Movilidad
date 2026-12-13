namespace LogisticaBackend.DTOs;

public sealed record UsuarioDto(
    Guid Id,
    string Email,
    string NombreCompleto,
    string? Rol,
    bool Activo,
    bool Tiene2fa,
    bool DebeCambiarPassword,
    bool Bloqueado,
    DateTime CreadoEn,
    DateTime? UltimoAcceso,
    /// <summary>Aún no configura el 2FA.</summary>
    bool PendienteActivacion,
    DateTime? PasswordTemporalExpiraEn,
    /// <summary>La contraseña temporal venció o ya se usó: hay que generar otra.</summary>
    bool PasswordTemporalInutilizable,
    /// <summary>Cambia con cada foto: va en la URL para no mostrar la anterior desde la caché. Null: sin foto.</summary>
    string? Foto);

public sealed record FotoPerfilDto(string Foto);

public sealed record CrearUsuarioDto(string Email, string NombreCompleto, string Rol);

/// <summary>La contraseña temporal se muestra una sola vez; no se puede volver a consultar.</summary>
public sealed record UsuarioCreadoDto(UsuarioDto Usuario, string PasswordTemporal);

public sealed record CambiarRolDto(string Rol);

public sealed record CambiarEstadoDto(bool Activo);

/// <summary>Sesión abierta. La IP y el agente van abreviados.</summary>
public sealed record SesionUsuarioDto(Guid Id, DateTime CreadaEn, DateTime UltimoUsoEn, string? Ip, string? Agente, bool EsActual);
