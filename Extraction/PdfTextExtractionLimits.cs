using NodiaApi.Knowledge;

namespace NodiaApi.Extraction;

/// <summary>
/// Gränser för textutvinning ur PDF. De skyddar servern (minne och CPU) och håller
/// textmängden rimlig för nästa steg, där texten skickas till en AI-modell.
/// </summary>
public static class PdfTextExtractionLimits
{
    /// <summary>
    /// Max filstorlek som läses in i minnet. Samma gräns som vid uppladdning – en fil i
    /// lagringen ska aldrig vara större, men vi litar inte på det (försvar på djupet).
    /// </summary>
    public const long MaxFileBytes = DocumentUploadLimits.MaxFileBytes;

    /// <summary>Max antal sidor. Ett leverantörsdatablad har normalt 1–10 sidor.</summary>
    public const int MaxPages = 50;

    /// <summary>
    /// Max antal tecken utvunnen text (cirka 25 000 tokens). Räcker gott för ett datablad
    /// och sätter ett tak för vad ett AI-anrop kan kosta.
    /// </summary>
    public const int MaxTextChars = 100_000;
}
