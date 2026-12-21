using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace LogisticaBackend.Services.Expedientes;

// Lo que queda en el expediente. El orden de las propiedades es el de declaración y las listas van
// ordenadas por id: con los mismos datos, el JSON (y su hash) es siempre el mismo.

public sealed record ExpedienteConductor(int Id, string Codigo, string Nombre);

public sealed record ExpedienteDatosViaje(
    int Id, int? SpItemId, ExpedienteConductor Conductor, int VehiculoId, string Placa, string Origen, string Destino, string Cliente,
    string? Manifiesto, decimal Flete, DateOnly FechaInicio, DateOnly? FechaFin, string ModoLiquidacion);

public sealed record ExpedienteFoto(long Id, string Sha256, string ContentType);

/// <param name="SpItemId">Null si lo cargó la oficina (no tiene elemento en SharePoint).</param>
/// <param name="Origen">AppConductor o CargadoPorOficina.</param>
/// <param name="CanalRecepcion">Cómo le llegó a la oficina (WhatsApp, Correspondencia…); null si vino de la app.</param>
public sealed record ExpedienteSoporte(
    int Id, int? SpItemId, string Tipo, string Categoria, string? CategoriaConductor, decimal ValorConductor, decimal? ValorLeido,
    decimal ValorAceptado, string? JustificacionAceptacion, string? NombreProveedor, string? NitProveedor, string? DvProveedor,
    string? Cufe, string? NumeroFactura, DateOnly? FechaFactura, string FuenteLectura, bool EditadoDespuesDeEnviar,
    Guid? AceptadoPor, DateTime? AceptadoEn, IReadOnlyList<ExpedienteFoto> Fotos,
    string Origen = "AppConductor", string? CanalRecepcion = null, Guid? CargadoPor = null, DateTime? CargadoEn = null);

public sealed record ExpedienteTraslado(int Id, DateOnly Fecha, decimal Valor, string Medio);

public sealed record ExpedienteJustificacion(int Id, string Categoria, decimal Valor, string Texto, Guid? CreadaPor, DateTime CreadaEn);

public sealed record ExpedienteCategoria(
    string Categoria, decimal Declarado, decimal Soportado, decimal PorRegla, decimal Diferencia, decimal Justificado, decimal PorJustificar);

public sealed record ExpedienteConciliacion(
    IReadOnlyList<ExpedienteCategoria> Categorias, decimal TotalDeclarado, decimal TotalSoportado, decimal Porcentaje, decimal TotalJustificado,
    decimal Calculado, decimal TotalTraslados, decimal SaldoViajeCalculado, decimal? TotalGastosEscrito, decimal? SaldoNuevoDeclarado);

public sealed record ExpedienteAlerta(
    long Id, string Codigo, string Clave, string Nivel, string Estado, string Detalle, int? SoporteId, Guid? DecididaPor, DateTime? DecididaEn,
    string? Comentario);

public sealed record ExpedienteAprobacion(
    Guid? AprobadoPor, string? AprobadoPorNombre, DateTime AprobadoEn, string Semaforo, string? Justificacion, decimal SaldoViaje,
    long? MovimientoCierreId);

public sealed record DatosExpediente(
    int Version, int Numero, ExpedienteDatosViaje Viaje, IReadOnlyList<ExpedienteSoporte> Soportes, IReadOnlyList<ExpedienteTraslado> Traslados,
    IReadOnlyList<ExpedienteJustificacion> Justificaciones, ExpedienteConciliacion Conciliacion, IReadOnlyList<ExpedienteAlerta> Alertas,
    ExpedienteAprobacion Aprobacion);

/// <summary>JSON canónico del expediente y su SHA-256.</summary>
public static class JsonExpediente
{
    /// <summary>2: cada soporte dice su origen (app u oficina), el canal y quién lo cargó.</summary>
    public const int VersionFormato = 2;

    // Sin sangría, camelCase, fechas ISO 8601 y caracteres fuera de ASCII escapados (\uXXXX): los
    // mismos datos dan siempre los mismos bytes, en cualquier máquina.
    private static readonly JsonSerializerOptions Opciones = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.Default,
    };

    public static string Serializar(DatosExpediente datos) => JsonSerializer.Serialize(datos, Opciones);

    public static string Sha256(string json) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));

    /// <summary>true si el hash guardado corresponde al JSON guardado.</summary>
    public static bool Verificar(string json, string sha256Guardado) =>
        string.Equals(Sha256(json), sha256Guardado, StringComparison.Ordinal);
}
