namespace LogisticaBackend.Domain.Entities;

/// <summary>De dónde entró un soporte.</summary>
public enum OrigenSoporte
{
    /// <summary>Lo envió el conductor desde la app (todos los anteriores a la carga desde la oficina).</summary>
    AppConductor,

    /// <summary>Lo cargó la oficina en el panel con las fotos que mandó el conductor (WhatsApp, correspondencia…).</summary>
    CargadoPorOficina,
}

/// <summary>Cómo le llegó a la oficina un soporte que cargó en el panel.</summary>
public enum CanalRecepcion
{
    WhatsApp,
    Correspondencia,
    Correo,
    Otro,
}

/// <summary>
/// Dónde se abrió un viaje. No se llama Origen porque <see cref="Viaje.Origen"/> ya es el lugar de origen.
/// </summary>
public enum CanalCreacionViaje
{
    /// <summary>Lo abrió una persona de la oficina en el panel.</summary>
    Panel,

    /// <summary>Lo abrió el conductor desde la app.</summary>
    AppConductor,
}
