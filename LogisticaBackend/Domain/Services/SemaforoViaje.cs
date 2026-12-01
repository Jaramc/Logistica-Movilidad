using LogisticaBackend.Domain.Entities;

namespace LogisticaBackend.Domain.Services;

public enum Semaforo
{
    Verde,
    Amarillo,
    Rojo
}

/// <summary>
/// Semáforo del viaje a partir de sus alertas (fase 3): Rojo si hay al menos una roja abierta o
/// aceptada; Amarillo si hay amarillas abiertas; Verde si no. Las Resuelta nunca cuentan, aunque
/// tengan una decisión; las Rechazadas tampoco (son un problema real que ya se registró).
/// </summary>
public static class SemaforoViaje
{
    public static Semaforo Calcular(IEnumerable<(NivelAlerta Nivel, EstadoAlerta Estado)> alertas)
    {
        var lista = alertas.ToList();
        if (lista.Any(a => a.Nivel == NivelAlerta.Roja && a.Estado is EstadoAlerta.Abierta or EstadoAlerta.Aceptada)) return Semaforo.Rojo;
        if (lista.Any(a => a.Nivel == NivelAlerta.Amarilla && a.Estado == EstadoAlerta.Abierta)) return Semaforo.Amarillo;
        return Semaforo.Verde;
    }
}
