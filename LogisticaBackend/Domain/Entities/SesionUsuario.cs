namespace LogisticaBackend.Domain.Entities;

/// <summary>
/// Sesión abierta de un usuario (H08, H09). Su id viaja como claim dentro de la cookie cifrada: si la
/// fila no existe o está revocada, la cookie no sirve, aunque no haya vencido.
/// </summary>
public class SesionUsuario
{
    /// <summary>128 bits aleatorios (no un GUID v4, que tiene 122).</summary>
    public Guid Id { get; set; }
    public Guid UsuarioId { get; set; }
    public Usuario? Usuario { get; set; }
    public DateTime CreadaEn { get; set; }

    /// <summary>Con precisión de un minuto: no se escribe en cada petición.</summary>
    public DateTime UltimoUsoEn { get; set; }

    /// <summary>Abreviada: la red (190.0.2.x), no la dirección completa.</summary>
    public string? Ip { get; set; }

    /// <summary>Abreviado: navegador y sistema ("Chrome en Windows").</summary>
    public string? Agente { get; set; }
    public DateTime? RevocadaEn { get; set; }
}
