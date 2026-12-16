using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace NodiaApi.Extraction;

/// <summary>Vad som är fel med ett fält.</summary>
public enum ProductIssueCode
{
    /// <summary>Obligatoriskt fält saknas eller är tomt.</summary>
    Required,

    /// <summary>Längre än gränsen i <see cref="ProductDataLimits"/>.</summary>
    TooLong,

    /// <summary>Otillåtna tecken, t.ex. styrtecken eller &lt; &gt; ; (gäller artikelnummer).</summary>
    InvalidFormat,

    /// <summary>
    /// VARNING, inte fel: värdet står inte i dokumentets text. AI:n kan ha hittat på eller
    /// skrivit om det, så granskaren behöver kontrollera det mot PDF:en.
    /// </summary>
    NotFoundInSource,
}

/// <summary>Ett problem med ett fält. <see cref="Field"/> är ett av <see cref="ProductFields"/>.</summary>
public sealed record ProductFieldIssue(string Field, ProductIssueCode Code)
{
    /// <summary>Fel blockerar godkännande; en varning ska bara synas för granskaren.</summary>
    /// <remarks>Beräknas från <see cref="Code"/> och sparas därför inte i JSON (t.ex. i databasens ai_issues).</remarks>
    [JsonIgnore]
    public bool BlocksApproval => Code != ProductIssueCode.NotFoundInSource;
}

/// <summary>
/// Resultatet av en validering: den städade datan och alla problem. Datan returneras även när
/// det finns fel, så att granskaren kan se och rätta AI:ns förslag.
/// </summary>
public sealed record ProductValidationResult(ProductData Product, IReadOnlyList<ProductFieldIssue> Issues)
{
    public bool CanBeApproved => Issues.All(issue => !issue.BlocksApproval);
}

/// <summary>
/// Städar och kontrollerar <see cref="ProductData"/>. Samma regler gäller för AI:ns förslag
/// och för användarens korrigeringar, så att data aldrig blir godkänd på olika villkor.
///
/// Regler (schema v1):
///   supplierName  obligatoriskt, högst 200 tecken
///   productName   obligatoriskt, högst 200 tecken
///   articleNumber valfritt (null om AI:n inte hittar det), högst 64 tecken. Tillåtet:
///                 bokstäver i alla skriftsystem (t.ex. å, ü, ж), siffror, mellanslag och
///                 skiljetecken . , _ / : # + ( ) samt bindestreck och tankstreck. Börjar med
///                 bokstav eller siffra och slutar med bokstav, siffra eller ")". Styrtecken
///                 (t.ex. NUL) ger fel i stället för att tas bort; radbrytningar och tabbar
///                 räknas som mellanslag, eftersom PDF-text ofta bryter mitt i ett värde.
///   description   valfritt, högst 2 000 tecken, får ha stycken
///
/// Med dokumentets text som <c>sourceText</c> kontrolleras även att leverantör, produktnamn
/// och artikelnummer faktiskt står i dokumentet – ett billigt skydd mot påhittade värden.
/// Beskrivningen kontrolleras inte så, eftersom den gärna formuleras om.
/// </summary>
public static partial class ProductDataValidator
{
    // Vitlista: \p{L} bokstäver, \p{M} kombinerande tecken (t.ex. accenter), \p{Nd} siffror,
    // \p{Pd} bindestreck/tankstreck (–, ‐ …) – allt annat avvisas, t.ex. < > " ' ; { } @ * och emoji.
    [GeneratedRegex(
        @"^[\p{L}\p{Nd}](?:[\p{L}\p{M}\p{Nd}\p{Pd} ._,/:#+()]*[\p{L}\p{M}\p{Nd})])?$",
        RegexOptions.CultureInvariant)]
    private static partial Regex ArticleNumberPattern();

    public static ProductValidationResult Validate(ProductData input, string? sourceText = null)
    {
        ArgumentNullException.ThrowIfNull(input);

        var product = new ProductData(
            NormalizeLine(input.SupplierName),
            NormalizeLine(input.ProductName),
            NormalizeLine(input.ArticleNumber),
            NormalizeParagraphs(input.Description));

        var issues = new List<ProductFieldIssue>();

        CheckText(issues, ProductFields.SupplierName, product.SupplierName, required: true,
            ProductDataLimits.MaxSupplierNameChars);
        CheckText(issues, ProductFields.ProductName, product.ProductName, required: true,
            ProductDataLimits.MaxProductNameChars);
        CheckText(issues, ProductFields.ArticleNumber, product.ArticleNumber, required: false,
            ProductDataLimits.MaxArticleNumberChars);
        CheckText(issues, ProductFields.Description, product.Description, required: false,
            ProductDataLimits.MaxDescriptionChars);

        // Styrtecken kontrolleras i det OSTÄDADE värdet – städningen skulle annars ta bort dem.
        var articleNumberHasControlChars = input.ArticleNumber?.Any(IsNonWhitespaceControl) == true;
        if (!HasIssue(issues, ProductFields.ArticleNumber)
            && (articleNumberHasControlChars
                || (product.ArticleNumber is { } articleNumber && !ArticleNumberPattern().IsMatch(articleNumber))))
        {
            issues.Add(new(ProductFields.ArticleNumber, ProductIssueCode.InvalidFormat));
        }

        if (sourceText is not null)
        {
            // Förbereds en gång – texten kan vara upp till 100 000 tecken.
            var source = ForComparison(sourceText);
            CheckFoundInSource(issues, ProductFields.SupplierName, product.SupplierName, source);
            CheckFoundInSource(issues, ProductFields.ProductName, product.ProductName, source);
            CheckFoundInSource(issues, ProductFields.ArticleNumber, product.ArticleNumber, source);
        }

        return new ProductValidationResult(product, issues);
    }

    private static void CheckText(List<ProductFieldIssue> issues, string field, string? value, bool required, int maxChars)
    {
        if (value is null)
        {
            if (required)
                issues.Add(new(field, ProductIssueCode.Required));
        }
        else if (value.Length > maxChars)
        {
            issues.Add(new(field, ProductIssueCode.TooLong));
        }
    }

    private static void CheckFoundInSource(List<ProductFieldIssue> issues, string field, string? value, string source)
    {
        // Ett fält som redan har ett fel får ingen extra varning ovanpå.
        if (value is null || HasIssue(issues, field))
            return;

        if (!source.Contains(ForComparison(value), StringComparison.OrdinalIgnoreCase))
            issues.Add(new(field, ProductIssueCode.NotFoundInSource));
    }

    private static bool IsNonWhitespaceControl(char c) => char.IsControl(c) && !char.IsWhiteSpace(c);

    private static bool HasIssue(List<ProductFieldIssue> issues, string field) =>
        issues.Exists(issue => issue.Field == field);

    /// <summary>
    /// Gör jämförelsen med dokumenttexten tålig mot hur PDF-text ser ut: utan blanksteg
    /// (PDF:er bryter ofta rader och ord oväntat) och Unicode-normaliserad med NFKC, så att
    /// t.ex. ligaturen "ﬁ" blir "fi" och ett "å" som lagrats som "a" + ring blir ett tecken.
    /// </summary>
    private static string ForComparison(string text)
    {
        var normalized = text.Normalize(NormalizationForm.FormKC);
        var result = new StringBuilder(normalized.Length);
        foreach (var c in normalized)
        {
            if (!char.IsWhiteSpace(c) && !IsInvisible(c))
                result.Append(c);
        }
        return result.ToString();
    }

    /// <summary>
    /// Städar ett enradsfält: alla sorters blanksteg och radbrytningar blir ett mellanslag,
    /// osynliga tecken tas bort och tomt blir null.
    /// </summary>
    private static string? NormalizeLine(string? value)
    {
        if (value is null)
            return null;

        var result = new StringBuilder(value.Length);
        var pendingSpace = false;
        foreach (var c in value)
        {
            if (char.IsWhiteSpace(c))
            {
                pendingSpace = true;
            }
            else if (!IsInvisible(c))
            {
                if (pendingSpace && result.Length > 0)
                    result.Append(' ');
                result.Append(c);
                pendingSpace = false;
            }
        }

        return result.Length == 0 ? null : result.ToString();
    }

    /// <summary>
    /// Som <see cref="NormalizeLine"/>, men behåller stycken: högst en tom rad mellan
    /// textrader, radbrytningar som \n.
    /// </summary>
    private static string? NormalizeParagraphs(string? value)
    {
        if (value is null)
            return null;

        var result = new StringBuilder(value.Length);
        var emptyLinesInRow = 0;
        foreach (var rawLine in value.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = NormalizeLine(rawLine);
            if (line is null)
            {
                emptyLinesInRow++;
                continue;
            }

            if (result.Length > 0)
                result.Append(emptyLinesInRow > 0 ? "\n\n" : "\n");
            result.Append(line);
            emptyLinesInRow = 0;
        }

        return result.Length == 0 ? null : result.ToString();
    }

    /// <summary>
    /// Styrtecken (t.ex. NUL) och osynliga formattecken (t.ex. nollbreddsmellanslag och mjukt
    /// bindestreck). De syns inte för granskaren men kan få två värden som ser lika ut att
    /// vara olika – eller dölja innehåll.
    /// </summary>
    private static bool IsInvisible(char c) =>
        char.IsControl(c) || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format;
}
