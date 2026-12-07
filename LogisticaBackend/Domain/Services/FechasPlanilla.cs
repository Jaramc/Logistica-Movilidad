using System.Globalization;

namespace LogisticaBackend.Domain.Services;

/// <summary>
/// Reglas de las fechas de la planilla (H04). El viaje se cierra con la fecha final de la planilla
/// revisada, así que esa fecha debe caber en el viaje: no antes de su inicio, no después de hoy
/// (hora de Colombia) y no antes de la fecha inicial. Se aplican al guardar en el panel, al llegar
/// el borrador de la app (como aviso) y al aprobar.
/// </summary>
public static class FechasPlanilla
{
    /// <summary>Días de diferencia que se toleran entre la fecha de fin que puso el conductor en la app y la de la planilla.</summary>
    public const int ToleranciaDiasFechaApp = 1;

    /// <summary>Un error por campo ("FechaInicial" o "FechaFinal", como los de FluentValidation), con las fechas en el mensaje.</summary>
    public sealed record ErrorFecha(string Campo, string Mensaje);

    /// <param name="accion">Lo que hay que hacer después de corregir: "guardar" o "aprobar".</param>
    public static List<ErrorFecha> Validar(DateOnly fechaInicial, DateOnly fechaFinal, DateOnly inicioViaje, DateOnly hoy, string accion)
    {
        var errores = new List<ErrorFecha>();
        var cierre = $"Corrígela antes de {accion}.";
        if (fechaInicial > hoy)
            errores.Add(new("FechaInicial", $"La fecha inicial de la planilla ({Texto(fechaInicial)}) es posterior a hoy ({Texto(hoy)}). {cierre}"));
        if (fechaFinal < inicioViaje)
            errores.Add(new("FechaFinal", $"La fecha final de la planilla ({Texto(fechaFinal)}) es anterior al inicio del viaje ({Texto(inicioViaje)}). {cierre}"));
        if (fechaFinal > hoy)
            errores.Add(new("FechaFinal", $"La fecha final de la planilla ({Texto(fechaFinal)}) es posterior a hoy ({Texto(hoy)}). {cierre}"));
        if (fechaInicial > fechaFinal)
            errores.Add(new("FechaInicial", $"La fecha inicial de la planilla ({Texto(fechaInicial)}) es posterior a la fecha final ({Texto(fechaFinal)}). {cierre}"));
        return errores;
    }

    /// <summary>Errores agrupados por campo, para un 422 con errores de validación.</summary>
    public static Dictionary<string, string[]> PorCampo(IEnumerable<ErrorFecha> errores) =>
        errores.GroupBy(e => e.Campo).ToDictionary(g => g.Key, g => g.Select(e => e.Mensaje).ToArray());

    /// <summary>
    /// Advertencia (no bloquea) si la fecha de fin que puso el conductor en la app difiere en más de un
    /// día de la fecha final de la planilla. Prevalece la planilla revisada.
    /// </summary>
    public static string? AdvertenciaFechaApp(DateOnly? fechaFinApp, DateOnly fechaFinalPlanilla)
    {
        if (fechaFinApp is not { } app) return null;
        if (Math.Abs(app.DayNumber - fechaFinalPlanilla.DayNumber) <= ToleranciaDiasFechaApp) return null;
        return $"El conductor puso en la app que el viaje terminó el {Texto(app)}, pero la planilla dice {Texto(fechaFinalPlanilla)}. " +
            "El viaje se cierra con la fecha de la planilla.";
    }

    public static string Texto(DateOnly fecha) => fecha.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
}
