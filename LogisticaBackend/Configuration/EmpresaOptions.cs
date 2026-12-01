namespace LogisticaBackend.Configuration;

/// <summary>Datos de la empresa. Sección "Empresa". El NIT va en user-secrets (el repositorio es público).</summary>
public class EmpresaOptions
{
    public const string SectionName = "Empresa";

    /// <summary>NIT sin DV, solo dígitos. A07 compara el comprador de las facturas contra este valor. Obligatorio en Production.</summary>
    public string? Nit { get; set; }
}
