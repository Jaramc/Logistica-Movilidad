namespace LogisticaBackend.Domain.Entities;

/// <summary>
/// Veces seguidas que se empezó a abrir una imagen sin terminar (H31). La fila se confirma antes de abrirla y se borra
/// al terminar: si el proceso muere a mitad de camino, el intento queda contado.
/// </summary>
public class AperturaImagen
{
    /// <summary>Fallos seguidos tras los que la imagen no se vuelve a abrir.</summary>
    public const int MaximoIntentos = 3;

    /// <summary>SHA-256 del contenido, en hexadecimal.</summary>
    public string Sha256 { get; set; } = string.Empty;

    public int Intentos { get; set; }
}
