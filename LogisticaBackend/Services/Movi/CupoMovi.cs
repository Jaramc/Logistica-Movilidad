using LogisticaBackend.Domain.Services;
using Microsoft.Extensions.Options;

namespace LogisticaBackend.Services.Movi;

public enum ResultadoCupo
{
    Permitido,
    AgotadoPersona,
    AgotadoPanel,
}

/// <summary>
/// Cupo diario de preguntas a Movi, por persona y para todo el panel, para que el consumo de tokens tenga techo.
/// El día es el de Colombia. Se lleva en memoria: si la API se reinicia, el conteo del día vuelve a cero (el saldo
/// prepagado de la cuenta de Claude sigue siendo el tope real de dinero).
/// </summary>
public sealed class CupoMovi
{
    private readonly IOptionsMonitor<MoviOptions> _opciones;
    private readonly TimeProvider _reloj;
    private readonly object _candado = new();
    private readonly Dictionary<string, int> _porPersona = [];
    private DateOnly _dia;
    private int _total;

    public CupoMovi(IOptionsMonitor<MoviOptions> opciones, TimeProvider reloj)
    {
        _opciones = opciones;
        _reloj = reloj;
    }

    /// <summary>Cuenta una pregunta si cabe en los dos cupos; si alguno está lleno, no cuenta nada.</summary>
    public ResultadoCupo IntentarConsumir(string persona)
    {
        var o = _opciones.CurrentValue;
        var hoy = FechaNegocio.Hoy(_reloj);
        lock (_candado)
        {
            if (hoy != _dia)
            {
                _dia = hoy;
                _total = 0;
                _porPersona.Clear();
            }
            _porPersona.TryGetValue(persona, out var usadas);
            if (o.CupoDiarioPorUsuario > 0 && usadas >= o.CupoDiarioPorUsuario) return ResultadoCupo.AgotadoPersona;
            if (o.CupoDiarioTotal > 0 && _total >= o.CupoDiarioTotal) return ResultadoCupo.AgotadoPanel;
            _porPersona[persona] = usadas + 1;
            _total++;
            return ResultadoCupo.Permitido;
        }
    }
}
