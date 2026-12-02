using LogisticaBackend.Domain.Entities;

namespace LogisticaBackend.Domain.Services;

/// <summary>
/// Semáforo del viaje a partir de sus alertas (fase 3): Rojo si hay al menos una roja abierta,
/// aceptada o rechazada (una rechazada es "un problema real": no deja el viaje en verde); Amarillo si
/// hay amarillas abiertas; Verde si no. Las amarillas decididas (aceptadas o rechazadas) no cuentan.
/// Las Resuelta nunca cuentan, aunque tengan una decisión.
/// </summary>
public static class SemaforoViaje
{
    public static Semaforo Calcular(IEnumerable<(NivelAlerta Nivel, EstadoAlerta Estado)> alertas)
    {
        var lista = alertas.ToList();
        if (lista.Any(a => a.Nivel == NivelAlerta.Roja && a.Estado is EstadoAlerta.Abierta or EstadoAlerta.Aceptada or EstadoAlerta.Rechazada)) return Semaforo.Rojo;
        if (lista.Any(a => a.Nivel == NivelAlerta.Amarilla && a.Estado == EstadoAlerta.Abierta)) return Semaforo.Amarillo;
        return Semaforo.Verde;
    }
}
