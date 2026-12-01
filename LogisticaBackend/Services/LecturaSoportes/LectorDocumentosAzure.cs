using Azure;
using Azure.AI.FormRecognizer.DocumentAnalysis;
using LogisticaBackend.Configuration;
using LogisticaBackend.Domain.Entities;
using Microsoft.Extensions.Options;

namespace LogisticaBackend.Services.LecturaSoportes;

/// <summary>Lo que Azure leyó de un soporte. Todo puede venir vacío.</summary>
/// <param name="Proveedor">NIT del proveedor tal como lo escribió (con o sin DV), o null.</param>
/// <param name="Confianza">Confianza del campo del total, entre 0 y 1.</param>
/// <param name="Numero">Número de la factura (InvoiceId); los recibos no lo traen.</param>
/// <param name="Comprador">NIT o documento del comprador (CustomerTaxId) tal como se leyó; solo facturas.</param>
public record LecturaAzure(decimal? Valor, string? Proveedor, string? NombreProveedor, DateOnly? Fecha, decimal? Confianza, string? Numero = null,
    string? Comprador = null);

/// <summary>Lectura de soportes con Azure Document Intelligence (modelos prebuilt).</summary>
public interface ILectorDocumentosAzure
{
    /// <summary>false si Azure no está configurado (desarrollo sin credenciales).</summary>
    bool Disponible { get; }

    /// <summary>
    /// Lee el documento. Devuelve null si Azure rechaza el archivo (4xx distinto de 429): reintentar
    /// no lo arregla. Lanza la excepción si el fallo es transitorio (429, 5xx, red), para reintentar
    /// en el siguiente ciclo.
    /// </summary>
    Task<LecturaAzure?> LeerAsync(Stream contenido, TipoSoporte tipo, CancellationToken cancellationToken = default);
}

/// <summary>
/// Usa el DocumentAnalysisClient que ya existe: prebuilt-invoice para facturas electrónicas y
/// prebuilt-receipt para tiquetes de peaje y recibos POS.
/// </summary>
public sealed class LectorDocumentosAzure(DocumentAnalysisClient cliente, IOptions<AzureOcrOptions> opciones, ILogger<LectorDocumentosAzure> log)
    : ILectorDocumentosAzure
{
    public bool Disponible =>
        !string.IsNullOrWhiteSpace(opciones.Value.Endpoint) && !string.IsNullOrWhiteSpace(opciones.Value.ApiKey);

    public static string Modelo(TipoSoporte tipo) => tipo == TipoSoporte.FacturaElectronica ? "prebuilt-invoice" : "prebuilt-receipt";

    public async Task<LecturaAzure?> LeerAsync(Stream contenido, TipoSoporte tipo, CancellationToken cancellationToken = default)
    {
        AnalyzeResult resultado;
        try
        {
            var operacion = await cliente.AnalyzeDocumentAsync(WaitUntil.Completed, Modelo(tipo), contenido, new AnalyzeDocumentOptions(), cancellationToken);
            resultado = operacion.Value;
        }
        catch (RequestFailedException ex) when (ex.Status is >= 400 and < 500 and not 429 and not 408)
        {
            // Solo código y estado: el cuerpo de la respuesta podría traer datos del documento.
            log.LogWarning("Azure rechazó el soporte. Código: {Codigo}. Estado: {Estado}.", ex.ErrorCode, ex.Status);
            return null;
        }

        if (resultado.Documents is not { Count: > 0 }) return new LecturaAzure(null, null, null, null, null);
        var campos = resultado.Documents[0].Fields;

        return tipo == TipoSoporte.FacturaElectronica
            ? new LecturaAzure(Monto(campos, "InvoiceTotal"), Texto(campos, "VendorTaxId"), Texto(campos, "VendorName"),
                Fecha(campos, "InvoiceDate"), Confianza(campos, "InvoiceTotal"), Texto(campos, "InvoiceId"), Texto(campos, "CustomerTaxId"))
            : new LecturaAzure(Monto(campos, "Total"), Texto(campos, "MerchantTaxId"), Texto(campos, "MerchantName"),
                Fecha(campos, "TransactionDate"), Confianza(campos, "Total"));
    }

    private static DocumentField? Campo(IReadOnlyDictionary<string, DocumentField> campos, string nombre) =>
        campos.TryGetValue(nombre, out var campo) ? campo : null;

    private static decimal? Monto(IReadOnlyDictionary<string, DocumentField> campos, string nombre)
    {
        var campo = Campo(campos, nombre);
        double? valor = campo?.FieldType switch
        {
            DocumentFieldType.Currency => campo.Value.AsCurrency().Amount,
            DocumentFieldType.Double => campo.Value.AsDouble(),
            DocumentFieldType.Int64 => campo.Value.AsInt64(),
            _ => null,
        };
        return valor is { } v && double.IsFinite(v) && v >= 0 ? Math.Round((decimal)v, 2) : null;
    }

    private static string? Texto(IReadOnlyDictionary<string, DocumentField> campos, string nombre)
    {
        var campo = Campo(campos, nombre);
        return campo?.FieldType == DocumentFieldType.String ? campo.Value.AsString()?.Trim() : campo?.Content?.Trim();
    }

    private static DateOnly? Fecha(IReadOnlyDictionary<string, DocumentField> campos, string nombre)
    {
        var campo = Campo(campos, nombre);
        return campo?.FieldType == DocumentFieldType.Date ? DateOnly.FromDateTime(campo.Value.AsDate().Date) : null;
    }

    private static decimal? Confianza(IReadOnlyDictionary<string, DocumentField> campos, string nombre) =>
        Campo(campos, nombre)?.Confidence is { } c ? Math.Round((decimal)Math.Clamp(c, 0f, 1f), 4) : null;
}
