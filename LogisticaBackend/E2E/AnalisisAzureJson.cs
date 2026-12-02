using System.Globalization;
using System.Text.Json;
using Azure.AI.FormRecognizer.DocumentAnalysis;

namespace LogisticaBackend.E2E;

/// <summary>
/// Convierte una respuesta de Azure Document Intelligence guardada como JSON (formato de la REST,
/// api-version 2023-07-31, solo <c>tables</c> y <c>documents</c>) en el <see cref="AnalyzeResult"/>
/// del SDK. Lo usan el falso de Azure del entorno E2E y las pruebas de la planilla real.
/// Tipos de campo admitidos: string, number, integer, currency, date, array y object.
/// </summary>
public static class AnalisisAzureJson
{
    public static AnalyzeResult Convertir(JsonElement raiz)
    {
        var tablas = raiz.TryGetProperty("tables", out var t) ? t.EnumerateArray().Select(Tabla).ToList() : [];
        var documentos = raiz.TryGetProperty("documents", out var d)
            ? d.EnumerateArray().Select(doc => DocumentAnalysisModelFactory.AnalyzedDocument(
                doc.GetProperty("docType").GetString()!,
                Array.Empty<BoundingRegion>(),
                Array.Empty<DocumentSpan>(),
                doc.GetProperty("fields").EnumerateObject().ToDictionary(p => p.Name, p => Campo(p.Value)),
                doc.GetProperty("confidence").GetSingle())).ToList()
            : [];

        return DocumentAnalysisModelFactory.AnalyzeResult(
            raiz.GetProperty("modelId").GetString()!, "contenido",
            Array.Empty<DocumentPage>(), tablas, Array.Empty<DocumentKeyValuePair>(),
            Array.Empty<DocumentStyle>(), Array.Empty<DocumentLanguage>(), documentos);
    }

    private static DocumentTable Tabla(JsonElement t) => DocumentAnalysisModelFactory.DocumentTable(
        t.GetProperty("rowCount").GetInt32(),
        t.GetProperty("columnCount").GetInt32(),
        t.GetProperty("cells").EnumerateArray().Select(c => DocumentAnalysisModelFactory.DocumentTableCell(
            DocumentTableCellKind.Content,
            c.GetProperty("rowIndex").GetInt32(),
            c.GetProperty("columnIndex").GetInt32(),
            c.GetProperty("rowSpan").GetInt32(),
            c.GetProperty("columnSpan").GetInt32(),
            c.GetProperty("content").GetString()!,
            Array.Empty<BoundingRegion>(),
            Array.Empty<DocumentSpan>())).ToList(),
        Array.Empty<BoundingRegion>(),
        Array.Empty<DocumentSpan>());

    private static DocumentField Campo(JsonElement f)
    {
        var tipo = f.GetProperty("type").GetString();
        var content = f.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
        float? confianza = f.TryGetProperty("confidence", out var conf) && conf.ValueKind == JsonValueKind.Number ? conf.GetSingle() : null;
        var (tipoCampo, valor) = tipo switch
        {
            "array" => (DocumentFieldType.List, DocumentAnalysisModelFactory.DocumentFieldValueWithListFieldType(
                f.GetProperty("valueArray").EnumerateArray().Select(Campo).ToList())),
            "object" => (DocumentFieldType.Dictionary, DocumentAnalysisModelFactory.DocumentFieldValueWithDictionaryFieldType(
                f.GetProperty("valueObject").EnumerateObject().ToDictionary(p => p.Name, p => Campo(p.Value)))),
            "currency" => (DocumentFieldType.Currency, DocumentAnalysisModelFactory.DocumentFieldValueWithCurrencyFieldType(
                DocumentAnalysisModelFactory.CurrencyValue(
                    f.GetProperty("valueCurrency").GetProperty("amount").GetDouble(),
                    f.GetProperty("valueCurrency").TryGetProperty("currencySymbol", out var s) ? s.GetString() : "$",
                    f.GetProperty("valueCurrency").TryGetProperty("currencyCode", out var cc) ? cc.GetString() : "COP"))),
            "number" => (DocumentFieldType.Double, DocumentAnalysisModelFactory.DocumentFieldValueWithDoubleFieldType(
                f.GetProperty("valueNumber").GetDouble())),
            "integer" => (DocumentFieldType.Int64, DocumentAnalysisModelFactory.DocumentFieldValueWithInt64FieldType(
                f.GetProperty("valueInteger").GetInt32())),
            "date" => (DocumentFieldType.Date, DocumentAnalysisModelFactory.DocumentFieldValueWithDateFieldType(
                DateTimeOffset.ParseExact(f.GetProperty("valueDate").GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal))),
            "string" when f.TryGetProperty("valueString", out var vs) => (DocumentFieldType.String,
                DocumentAnalysisModelFactory.DocumentFieldValueWithStringFieldType(vs.GetString() ?? string.Empty)),
            _ => (DocumentFieldType.String, DocumentAnalysisModelFactory.DocumentFieldValueWithStringFieldType(content ?? string.Empty)),
        };
        return DocumentAnalysisModelFactory.DocumentField(tipoCampo, valor, content!,
            Array.Empty<BoundingRegion>(), Array.Empty<DocumentSpan>(), confianza ?? 0f);
    }
}
