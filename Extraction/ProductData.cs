namespace NodiaApi.Extraction;

/// <summary>
/// Produktinformation ur ett leverantörsdokument – schema version 1.
///
/// Samma form används för AI:ns förslag och för användarens korrigerade version. Alla fält
/// är nullbara: AI:n ska svara null hellre än att gissa, och användaren kan spara ett utkast
/// innan allt är ifyllt. Vad som krävs för att få GODKÄNNA avgör
/// <see cref="ProductDataValidator"/>, inte typen.
///
/// Leverantörsneutral: varken Gemini, Azure OpenAI eller någon annan AI-tjänst syns här.
/// </summary>
public sealed record ProductData(
    string? SupplierName,
    string? ProductName,
    string? ArticleNumber,
    string? Description);

/// <summary>
/// Fältnamnen i JSON (camelCase). Används av parsern, i felrapporter per fält och – i senare
/// steg – i JSON-schemat till AI:n, så att namnen bara finns på ett ställe.
/// </summary>
public static class ProductFields
{
    public const string SupplierName = "supplierName";
    public const string ProductName = "productName";
    public const string ArticleNumber = "articleNumber";
    public const string Description = "description";

    public static readonly IReadOnlyList<string> All = [SupplierName, ProductName, ArticleNumber, Description];
}

/// <summary>
/// Gränser för produktdata. Ändras de här kan även <see cref="ProductData"/>-schemats
/// version behöva höjas.
/// </summary>
public static class ProductDataLimits
{
    public const int SchemaVersion = 1;

    public const int MaxSupplierNameChars = 200;
    public const int MaxProductNameChars = 200;
    public const int MaxArticleNumberChars = 64;
    public const int MaxDescriptionChars = 2_000;

    /// <summary>
    /// Största JSON-svar som över huvud taget tolkas. Fälten ovan ryms med god marginal,
    /// även om varje tecken skulle vara kodat som \uXXXX.
    /// </summary>
    public const int MaxJsonChars = 20_000;
}
