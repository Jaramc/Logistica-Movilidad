namespace LogisticaBackend.Services;

/// <summary>
/// Error de regla de negocio (no de validación de campos) con un mensaje seguro para mostrar al
/// usuario y el código HTTP que el GlobalExceptionHandler debe devolver (409, 422, ...).
/// </summary>
public sealed class ReglaDeNegocioException : Exception
{
    public int StatusCode { get; }

    /// <summary>Datos extra para el cliente (van como extensiones del ProblemDetails). Nunca datos personales.</summary>
    public IReadOnlyDictionary<string, object?>? Extensiones { get; }

    public ReglaDeNegocioException(int statusCode, string mensaje, IReadOnlyDictionary<string, object?>? extensiones = null) : base(mensaje)
    {
        StatusCode = statusCode;
        Extensiones = extensiones;
    }
}
