using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace LogisticaBackend.Services;

/// <summary>La imagen agotó los intentos de abrirse y no se abre más (H31).</summary>
public sealed class ImagenAgotadaException() : Exception("La imagen agotó los intentos de abrirse.");

/// <summary>
/// Cuenta cada intento de abrir una imagen antes de leerla, en su propia conexión: queda confirmado aunque la
/// transacción en curso se deshaga o el proceso muera. Así una imagen que tumbe el proceso no se abre en cada ciclo.
/// Además deja abrir una sola imagen a la vez en todo el backend (es singleton): la memoria de dos no se suma.
/// </summary>
public sealed class AperturaImagenes(IServiceScopeFactory scopes)
{
    private readonly SemaphoreSlim _turno = new(1, 1);

    /// <summary>Espera su turno, cuenta el intento, abre la imagen y, si termina, borra la cuenta.</summary>
    /// <exception cref="ImagenAgotadaException">Ya no le quedan intentos; no se llamó a <paramref name="abrir"/>.</exception>
    public async Task<T> AbrirAsync<T>(string sha256, Func<Task<T>> abrir, CancellationToken ct)
    {
        // El turno va antes de contar: esperar no gasta intentos. Nadie abre una imagen dentro de otra apertura.
        await _turno.WaitAsync(ct);
        try
        {
            return await AbrirEnTurnoAsync(sha256, abrir, ct);
        }
        finally
        {
            _turno.Release();
        }
    }

    private async Task<T> AbrirEnTurnoAsync<T>(string sha256, Func<Task<T>> abrir, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var contado = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO aperturas_imagen AS a (sha256, intentos) VALUES ({sha256}, 1)
            ON CONFLICT (sha256) DO UPDATE SET intentos = a.intentos + 1 WHERE a.intentos < {AperturaImagen.MaximoIntentos}
            """, ct);
        if (contado == 0) throw new ImagenAgotadaException();

        T resultado;
        try
        {
            resultado = await abrir();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Un apagado normal a mitad de la lectura no es culpa de la imagen.
            await db.AperturasImagen.Where(a => a.Sha256 == sha256)
                .ExecuteUpdateAsync(u => u.SetProperty(a => a.Intentos, a => a.Intentos - 1), CancellationToken.None);
            throw;
        }
        await db.AperturasImagen.Where(a => a.Sha256 == sha256).ExecuteDeleteAsync(CancellationToken.None);
        return resultado;
    }
}
