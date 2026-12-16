using System.Text.Json;

namespace NodiaApi.Extraction;

/// <summary>Varför ett JSON-svar inte kunde tolkas som <see cref="ProductData"/>.</summary>
public enum ProductParseError
{
    /// <summary>Längre än <see cref="ProductDataLimits.MaxJsonChars"/>.</summary>
    TooLarge,

    /// <summary>Inte giltig JSON (även markdown runt JSON, kommentarer, avslutande komma …).</summary>
    InvalidJson,

    /// <summary>Giltig JSON, men inte ett objekt (t.ex. en lista, en sträng eller null).</summary>
    NotAnObject,

    /// <summary>Ett fält som inte finns i schemat (namnen är skiftlägeskänsliga).</summary>
    UnknownProperty,

    /// <summary>Samma fält förekommer två gånger.</summary>
    DuplicateProperty,

    /// <summary>Ett fält har ett värde som varken är en sträng eller null.</summary>
    WrongType,
}

/// <summary>Resultatet av <see cref="ProductDataParser.Parse"/>: ANTINGEN data ELLER ett fel.</summary>
public sealed record ProductParseResult
{
    private ProductParseResult(ProductData? data, ProductParseError? error)
    {
        Data = data;
        Error = error;
    }

    /// <summary>Tolkad men ännu INTE validerad data. null vid fel.</summary>
    public ProductData? Data { get; }

    public ProductParseError? Error { get; }

    public bool IsSuccess => Error is null;

    public static ProductParseResult Success(ProductData data) => new(data, null);

    public static ProductParseResult Failure(ProductParseError error) => new(null, error);
}

/// <summary>
/// Tolkar ett AI-svar strikt som <see cref="ProductData"/>. AI-svaret är opålitlig indata:
/// det som inte följer schemat exakt avvisas i sin helhet – inget repareras eller gissas.
///
/// Saknade fält räknas som null (vissa AI-tjänster utelämnar null-fält), men okända fält,
/// fel typer och dubbletter betyder att AI:n inte följt schemat, och då litar vi inte heller
/// på resten av svaret.
///
/// Parsern avgör bara FORMEN. Innehållet kontrolleras av <see cref="ProductDataValidator"/>.
/// </summary>
public static class ProductDataParser
{
    private static readonly JsonDocumentOptions Options = new()
    {
        // Ett platt objekt behöver ingen djup nästling; djupt nästlad JSON avvisas tidigt.
        MaxDepth = 8,
        CommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
    };

    public static ProductParseResult Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        // Storleken kontrolleras innan något tolkas.
        if (json.Length > ProductDataLimits.MaxJsonChars)
            return ProductParseResult.Failure(ProductParseError.TooLarge);

        try
        {
            using var document = JsonDocument.Parse(json, Options);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return ProductParseResult.Failure(ProductParseError.NotAnObject);

            // Ordinal = exakt, skiftlägeskänslig jämförelse: "SupplierName" är ett okänt fält.
            var values = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var property in root.EnumerateObject())
            {
                if (!ProductFields.All.Contains(property.Name, StringComparer.Ordinal))
                    return ProductParseResult.Failure(ProductParseError.UnknownProperty);
                if (values.ContainsKey(property.Name))
                    return ProductParseResult.Failure(ProductParseError.DuplicateProperty);

                switch (property.Value.ValueKind)
                {
                    case JsonValueKind.String:
                        values[property.Name] = property.Value.GetString();
                        break;
                    case JsonValueKind.Null:
                        values[property.Name] = null;
                        break;
                    default:
                        // Siffror, true/false, objekt och listor: AI:n har inte följt schemat.
                        return ProductParseResult.Failure(ProductParseError.WrongType);
                }
            }

            return ProductParseResult.Success(new ProductData(
                values.GetValueOrDefault(ProductFields.SupplierName),
                values.GetValueOrDefault(ProductFields.ProductName),
                values.GetValueOrDefault(ProductFields.ArticleNumber),
                values.GetValueOrDefault(ProductFields.Description)));
        }
        catch (JsonException)
        {
            return ProductParseResult.Failure(ProductParseError.InvalidJson);
        }
        catch (InvalidOperationException)
        {
            // GetString() kastar detta för strängar som inte är giltig text, t.ex. "\uD800"
            // (ett ensamt surrogattecken).
            return ProductParseResult.Failure(ProductParseError.InvalidJson);
        }
    }
}
