using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;

namespace LogisticaBackend.Services;

/// <summary>
/// Outbox de la publicación hacia SharePoint (bloque 7). Toda operación que cambie lo que el
/// conductor debe ver agrega una PublicacionPendiente al mismo DbContext antes de su SaveChanges:
/// así queda en la misma transacción y, si la operación falla, no queda nada encolado. El worker la
/// publica en el siguiente ciclo y la marca cuando SharePoint responde bien.
/// </summary>
public static class Outbox
{
    public static void Encolar(AppDbContext db, int conductorId, string motivo, DateTime ahoraUtc) =>
        db.PublicacionesPendientes.Add(new PublicacionPendiente
        {
            ConductorId = conductorId,
            Motivo = motivo.Length <= 100 ? motivo : motivo[..100],
            CreadoEn = ahoraUtc,
        });
}
