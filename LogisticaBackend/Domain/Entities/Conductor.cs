namespace LogisticaBackend.Domain.Entities;

/// <summary>
/// Conductor identificado por su cédula, con una cuenta corriente propia (ver MovimientoSaldo).
/// Lo crea la administradora desde el panel; no hay registro público ni autoservicio.
/// </summary>
public class Conductor
{
    public int Id { get; set; }

    /// <summary>Código corto generado por el servidor (C01, C02, …), nunca editable.</summary>
    public string Codigo { get; set; } = string.Empty;

    public string NombreCompleto { get; set; } = string.Empty;

    public string Cedula { get; set; } = string.Empty;

    /// <summary>
    /// Id de objeto de la cuenta de Microsoft 365 (Entra ID) del conductor. Con él se resuelve el
    /// autor (createdBy.user.id) de los elementos que crea en SharePoint. Único cuando no es nulo.
    /// </summary>
    public Guid? EntraObjectId { get; set; }

    /// <summary>UPN de la cuenta de Microsoft 365, solo para mostrar. Se enmascara salvo al Administrador.</summary>
    public string? CuentaMicrosoft { get; set; }

    public bool Activo { get; set; } = true;

    /// <summary>
    /// Usuario de la app web del conductor (nombre de usuario = cédula, sin correo, rol Conductor). Lo crea un
    /// Administrador desde el panel con "Crear acceso"; null mientras no tenga acceso. Único cuando no es nulo.
    /// </summary>
    public Guid? UsuarioId { get; set; }
    public Usuario? Usuario { get; set; }

    /// <summary>Versión del texto de tratamiento de datos (Ley 1581) que aceptó en la app. Null: no lo ha aceptado.</summary>
    public string? VersionConsentimiento { get; set; }

    public DateTime? ConsentimientoAceptadoEn { get; set; }

    public DateTime CreadoEn { get; set; } = DateTime.UtcNow;
}
