using System.Collections.Concurrent;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Services.LecturaSoportes;

namespace LogisticaBackend.Tests.Integracion.Infraestructura;

/// <summary>
/// Doble de Azure Document Intelligence para los soportes. No sale a la red. La prueba decide qué
/// lee (por SHA-256 del archivo o por defecto), si está disponible y si falla de forma transitoria.
/// </summary>
public sealed class AzureSoportesFalso : ILectorDocumentosAzure
{
    private readonly ConcurrentDictionary<string, LecturaAzure?> _porHash = new();

    public bool Disponible { get; set; } = true;

    /// <summary>Lo que devuelve si el archivo no tiene una lectura programada. Null = Azure rechazó el archivo.</summary>
    public LecturaAzure? PorDefecto { get; set; }

    /// <summary>Si tiene valor, la próxima llamada lanza esta excepción (y se limpia).</summary>
    public Exception? FallarUnaVez { get; set; }

    /// <summary>Si tiene valor, todas las llamadas lanzan esta excepción hasta que se limpie.</summary>
    public Exception? FallarSiempre { get; set; }

    public ConcurrentQueue<TipoSoporte> Llamadas { get; } = new();

    public void Programar(byte[] archivo, LecturaAzure? lectura) =>
        _porHash[Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(archivo))] = lectura;

    public async Task<LecturaAzure?> LeerAsync(Stream contenido, TipoSoporte tipo, CancellationToken cancellationToken = default)
    {
        Llamadas.Enqueue(tipo);
        if (FallarSiempre is { } siempre) throw siempre;
        if (FallarUnaVez is { } ex)
        {
            FallarUnaVez = null;
            throw ex;
        }
        using var memoria = new MemoryStream();
        await contenido.CopyToAsync(memoria, cancellationToken);
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(memoria.ToArray()));
        return _porHash.TryGetValue(hash, out var lectura) ? lectura : PorDefecto;
    }
}
