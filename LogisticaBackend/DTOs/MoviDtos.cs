namespace LogisticaBackend.DTOs;

/// <summary>Rol: "usuario" o "movi". El último mensaje debe ser de la persona.</summary>
public record MensajeMoviDto(string Rol, string Texto);

public record ConversacionMoviDto(List<MensajeMoviDto> Mensajes);

public record EstadoMoviDto(bool Disponible);

public record TarjetaMoviDto(Guid Id, string Titulo, IReadOnlyList<string> Detalle, string Metodo, string Ruta,
    System.Text.Json.JsonElement Cuerpo, bool Idempotente);

public record RespuestaMoviDto(string Texto, IReadOnlyList<TarjetaMoviDto> Tarjetas);
