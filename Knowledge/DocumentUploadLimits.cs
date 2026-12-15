namespace NodiaApi.Knowledge;

/// <summary>Gränser för dokumentuppladdning. Samma maxstorlek gäller för bucketen (se STORAGE.md).</summary>
public static class DocumentUploadLimits
{
    /// <summary>Maxstorlek per fil: 25 MB.</summary>
    public const long MaxFileBytes = 25L * 1024 * 1024;

    /// <summary>Hela multipart-requesten: filen plus marginal för rubriker och boundary.</summary>
    public const long MaxRequestBytes = MaxFileBytes + 1024 * 1024;

    // ---- DOCX (ZIP) – skydd mot ZIP-bomber och orimliga arkiv --------------------------
    // Filen packas aldrig upp i sin helhet här; gränserna garanterar att den också går att
    // packa upp säkert senare (t.ex. vid textutvinning). Deklarerade storlekar kontrolleras,
    // och det enda vi faktiskt dekomprimerar läses med en hård övre gräns.

    /// <summary>Max antal poster i arkivet. Vanliga Word-dokument har några tiotal–hundratal.</summary>
    public const int MaxDocxEntries = 1000;

    /// <summary>Max uppackad storlek för en enskild post.</summary>
    public const long MaxDocxEntryUncompressedBytes = 100L * 1024 * 1024;

    /// <summary>Max uppackad storlek för hela arkivet.</summary>
    public const long MaxDocxTotalUncompressedBytes = 250L * 1024 * 1024;

    /// <summary>
    /// Max kompressionsgrad (uppackad / packad) för poster större än
    /// <see cref="CompressionRatioThresholdBytes"/>. Normal Word-XML ligger runt 5–30x;
    /// ZIP-bomber ligger på hundratals till miljontals gånger.
    /// </summary>
    public const int MaxDocxCompressionRatio = 200;

    public const long CompressionRatioThresholdBytes = 1024 * 1024;

    /// <summary>Max storlek på [Content_Types].xml, som är den enda post vi läser.</summary>
    public const int MaxContentTypesXmlBytes = 1024 * 1024;
}
