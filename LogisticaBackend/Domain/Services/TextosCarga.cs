using LogisticaBackend.Domain.Entities;

namespace LogisticaBackend.Domain.Services;

/// <summary>Textos de los soportes que carga la oficina (alerta A18, perfil del conductor y expediente).</summary>
public static class TextosCarga
{
    public const string CargadoPorLaOficina = "Cargado por la oficina";

    /// <summary>"WhatsApp", "Correspondencia"… El texto que llega del expediente puede ser cualquier cosa.</summary>
    public static string NombreCanal(string canal) =>
        Enum.TryParse<CanalRecepcion>(canal, out var c) ? NombreCanal(c) : canal;

    public static string NombreCanal(CanalRecepcion canal) => canal switch
    {
        CanalRecepcion.WhatsApp => "WhatsApp",
        CanalRecepcion.Correspondencia => "Correspondencia",
        CanalRecepcion.Correo => "Correo",
        _ => "Otro",
    };

    /// <summary>"Cargado por la oficina · WhatsApp".</summary>
    public static string Etiqueta(CanalRecepcion? canal) =>
        canal is { } c ? $"{CargadoPorLaOficina} · {NombreCanal(c)}" : CargadoPorLaOficina;
}
