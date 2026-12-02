using Azure;
using Azure.AI.FormRecognizer.DocumentAnalysis;

namespace LogisticaBackend.E2E;

/// <summary>
/// DocumentAnalysisClient del entorno E2E: nunca sale a la red. Reconoce el archivo por su SHA-256
/// en <see cref="CatalogoArchivosE2E"/> y devuelve su fixture. Los servicios reales
/// (PlanillaOcrService y LectorDocumentosAzure) procesan esa respuesta igual que en producción.
/// - Archivo desconocido o sin fixture: 400, como cuando Azure rechaza un documento.
/// - Archivo conocido pedido con otro modelo (p. ej. una factura subida como planilla): respuesta
///   sin documentos, como hace Azure con un documento que no corresponde al modelo.
/// </summary>
public sealed class AzureFalsoE2E(CatalogoArchivosE2E catalogo) : DocumentAnalysisClient
{
    public override async Task<AnalyzeDocumentOperation> AnalyzeDocumentAsync(WaitUntil waitUntil, string modelId, Stream document,
        AnalyzeDocumentOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        using var memoria = new MemoryStream();
        await document.CopyToAsync(memoria, cancellationToken);

        var archivo = catalogo.PorContenido(memoria.ToArray());
        var lectura = archivo is null ? null : catalogo.Lectura(archivo);
        if (lectura is null)
        {
            throw new RequestFailedException(400, "El falso de Azure (E2E) no reconoce el archivo.", "InvalidContent", null);
        }
        if (!string.Equals(lectura.ModelId, modelId, StringComparison.Ordinal))
        {
            lectura = DocumentAnalysisModelFactory.AnalyzeResult(modelId, string.Empty, Array.Empty<DocumentPage>(),
                Array.Empty<DocumentTable>(), Array.Empty<DocumentKeyValuePair>(), Array.Empty<DocumentStyle>(),
                Array.Empty<DocumentLanguage>(), Array.Empty<AnalyzedDocument>());
        }
        return new OperacionCompletada(lectura);
    }

    public override AnalyzeDocumentOperation AnalyzeDocument(WaitUntil waitUntil, string modelId, Stream document,
        AnalyzeDocumentOptions? options = null, CancellationToken cancellationToken = default) =>
        AnalyzeDocumentAsync(waitUntil, modelId, document, options, cancellationToken).GetAwaiter().GetResult();

    private sealed class OperacionCompletada(AnalyzeResult resultado) : AnalyzeDocumentOperation
    {
        public override AnalyzeResult Value => resultado;
        public override bool HasValue => true;
        public override bool HasCompleted => true;
        public override string Id => "e2e";
    }
}
