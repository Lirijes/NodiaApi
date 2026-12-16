namespace NodiaApi.Extraction;

/// <summary>
/// Utvinner text ur en PDF, t.ex. ett leverantörsdokument från <see cref="Storage.IDocumentStorage"/>.
///
/// - Filen är opålitlig indata. Fel i filen (trasig, skannad, för stor …) returneras som
///   <see cref="PdfTextExtractionResult.Error"/> – de kastas aldrig som undantag.
/// - Behörighet kontrolleras INTE här – anroparen har redan hämtat dokumentet via
///   företagets och kunskapsbasens medlemskapskontroll.
/// - Den utvunna texten är dokumentinnehåll och får aldrig loggas.
/// </summary>
public interface IPdfTextExtractor
{
    /// <summary>
    /// Läser <paramref name="pdf"/> (behöver inte vara sökbar) och utvinner texten.
    /// Strömmen stängs inte – anroparen äger den.
    /// </summary>
    /// <exception cref="OperationCanceledException">Om <paramref name="ct"/> avbryts.</exception>
    Task<PdfTextExtractionResult> ExtractAsync(Stream pdf, CancellationToken ct);
}
