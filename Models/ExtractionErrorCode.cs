namespace NodiaApi.Models;

/// <summary>
/// Varför en extraktion misslyckades. En FAST lista – råa felmeddelanden från PDF-läsaren
/// eller AI-tjänsten sparas aldrig (de kan innehålla dokumentinnehåll eller interna detaljer).
/// Lagras i snake_case ("pdf_no_text_layer") och stoppas av en CHECK-constraint.
///
/// Nya värden kräver en migration som uppdaterar CHECK-constrainten.
/// </summary>
public enum ExtractionErrorCode
{
    // Från textutvinningen (motsvarar Extraction.PdfTextExtractionError).
    PdfEmpty,
    PdfNoTextLayer,
    PdfCorrupt,
    PdfEncrypted,
    PdfTooLarge,
    PdfTooManyPages,
    PdfTooMuchText,

    // Från AI-steget.
    /// <summary>AI-tjänsten svarade inte (timeout, överbelastning, nätverksfel, felaktig nyckel …).</summary>
    AiUnavailable,

    /// <summary>AI-tjänsten vägrade svara, t.ex. av säkerhetsskäl.</summary>
    AiRefused,

    /// <summary>Svaret följde inte schemat (se Extraction.ProductDataParser).</summary>
    AiInvalidOutput,

    /// <summary>
    /// Avbröts innan den blev klar, t.ex. om servern startades om mitt i. Sätts av den som
    /// städar upp extraktioner som fastnat i <see cref="ExtractionStatus.Processing"/>.
    /// </summary>
    Interrupted,
}
