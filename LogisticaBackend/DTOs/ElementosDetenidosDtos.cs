namespace LogisticaBackend.DTOs;

/// <param name="Editor">Conductor que editó (código y nombre), o null si la cuenta no está vinculada a ninguno.</param>
/// <param name="EditorId">Id de objeto de Entra de quien editó.</param>
public record EdicionAjenaDto(string Version, Guid EditorId, string? Editor, DateTimeOffset? EditadoEn);

/// <summary>Elemento de SharePoint detenido: lo editó alguien distinto de su creador o falló al guardarse (H24).</summary>
/// <param name="Motivo">"EdicionAjena" o "ErrorPermanente".</param>
/// <param name="Error">Con ErrorPermanente: el último error al guardarlo.</param>
/// <param name="Version">xmin: se envía al liberar para no liberar ediciones que no se vieron.</param>
public record ElementoDetenidoDto(
    string Lista, int ItemId, Guid DuenoId, string? Dueno, DateTime DetenidoEn, List<EdicionAjenaDto> Ediciones, uint Version,
    string Motivo, string? Error);

/// <param name="Comentario">Obligatorio. Queda en la auditoría.</param>
public record LiberarElementoDto(string? Comentario, uint Version);
