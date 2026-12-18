using LogisticaBackend.Services.Movi;

namespace LogisticaBackend.Tests.Integracion.Infraestructura;

/// <summary>
/// Modelo de Movi para las pruebas: no llama a Gemini. El guion decide qué responde en cada ronda y se
/// guarda todo lo que se le mandó, para revisar qué recibió el modelo y en qué parte.
/// </summary>
public sealed class ModeloMoviGuionado : IModeloMovi
{
    public sealed record Peticion(string Instrucciones, IReadOnlyList<ParteConversacion> Conversacion);

    private readonly List<Peticion> _peticiones = [];

    public bool Disponible { get; set; } = true;

    /// <summary>Recibe la conversación hasta el momento y devuelve la respuesta del "modelo".</summary>
    public Func<IReadOnlyList<ParteConversacion>, RespuestaModelo> Guion { get; set; } = _ => new RespuestaModelo("Hola.", []);

    public IReadOnlyList<Peticion> Peticiones
    {
        get { lock (_peticiones) return _peticiones.ToList(); }
    }

    public void Reiniciar(Func<IReadOnlyList<ParteConversacion>, RespuestaModelo> guion)
    {
        lock (_peticiones) _peticiones.Clear();
        Guion = guion;
        Disponible = true;
    }

    public Task<RespuestaModelo> GenerarAsync(string instrucciones, IReadOnlyList<ParteConversacion> conversacion,
        IReadOnlyList<DeclaracionHerramienta> herramientas, CancellationToken cancellationToken)
    {
        lock (_peticiones) _peticiones.Add(new Peticion(instrucciones, conversacion.ToList()));
        return Task.FromResult(Guion(conversacion));
    }
}
