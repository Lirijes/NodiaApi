namespace NodiaApi.Extraction;

/// <summary>
/// Varför text inte kunde utvinnas. Alla är "förväntade" utfall av användarens fil – inte
/// serverfel – och kan visas för användaren som ett begripligt besked.
/// </summary>
public enum PdfTextExtractionError
{
    /// <summary>Giltig PDF utan text och utan bilder (t.ex. bara tomma sidor).</summary>
    Empty,

    /// <summary>Giltig PDF med bilder men utan text – troligen skannad. Kräver OCR, som inte stöds.</summary>
    NoTextLayer,

    /// <summary>Filen är inte en läsbar PDF (trasig, avkortad eller något annat än PDF).</summary>
    Corrupt,

    /// <summary>PDF:en är lösenordsskyddad.</summary>
    Encrypted,

    /// <summary>Filen är större än <see cref="PdfTextExtractionLimits.MaxFileBytes"/>.</summary>
    TooLarge,

    /// <summary>Fler sidor än <see cref="PdfTextExtractionLimits.MaxPages"/>.</summary>
    TooManyPages,

    /// <summary>Mer text än <see cref="PdfTextExtractionLimits.MaxTextChars"/>.</summary>
    TooMuchText,
}

/// <summary>
/// Resultatet av en textutvinning: ANTINGEN text och sidantal, ELLER ett fel.
/// Skapas bara via <see cref="Success"/> och <see cref="Failure"/>, så att ett
/// halvt ifyllt resultat (både text och fel) inte kan uppstå.
/// </summary>
public sealed record PdfTextExtractionResult
{
    private PdfTextExtractionResult(string text, int pageCount, PdfTextExtractionError? error)
    {
        Text = text;
        PageCount = pageCount;
        Error = error;
    }

    /// <summary>Utvunnen text, sidor åtskilda av en tom rad. Tom sträng vid fel.</summary>
    public string Text { get; }

    /// <summary>Antal sidor i dokumentet, eller 0 om det inte gick att läsa.</summary>
    public int PageCount { get; }

    /// <summary>null om utvinningen lyckades.</summary>
    public PdfTextExtractionError? Error { get; }

    public bool IsSuccess => Error is null;

    public static PdfTextExtractionResult Success(string text, int pageCount) => new(text, pageCount, null);

    public static PdfTextExtractionResult Failure(PdfTextExtractionError error, int pageCount = 0) =>
        new("", pageCount, error);
}
