using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace NodiaApi.Storage;

/// <summary>Kör <see cref="SupabaseStorageOptions.Validate"/> när inställningarna läses första gången.</summary>
public sealed class SupabaseStorageOptionsValidator : IValidateOptions<SupabaseStorageOptions>
{
    public ValidateOptionsResult Validate(string? name, SupabaseStorageOptions options) =>
        options.Validate() is { } error ? ValidateOptionsResult.Fail(error) : ValidateOptionsResult.Success;
}

/// <summary>
/// Konfiguration för Supabase Storage. Binds från sektionen "Supabase".
///
/// - <see cref="Url"/> finns redan i appsettings.json (samma som för JWT-valideringen).
/// - <see cref="SecretKey"/> är en server-nyckel (sb_secret_…) som kringgår RLS. Den får BARA
///   ligga i user-secrets / miljövariabler – aldrig i appsettings, Git, loggar eller frontend:
///     dotnet user-secrets set "Supabase:SecretKey" "sb_secret_..."
/// </summary>
public sealed partial class SupabaseStorageOptions
{
    public const string SectionName = "Supabase";
    public const string DefaultBucket = "knowledge-documents";

    public string? Url { get; set; }

    public string? SecretKey { get; set; }

    /// <summary>Privat bucket för kunskapsdokument.</summary>
    public string KnowledgeBucket { get; set; } = DefaultBucket;

    // Supabase bucket-id: gemener, siffror, bindestreck och understreck.
    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{2,62}$", RegexOptions.CultureInvariant)]
    private static partial Regex BucketPattern();

    /// <summary>Returnerar ett felmeddelande, eller null om allt är giltigt. Nämner aldrig nyckelns värde.</summary>
    public string? Validate()
    {
        if (!Uri.TryCreate(Url, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
            return "Supabase:Url must be an absolute https URL.";

        if (string.IsNullOrWhiteSpace(SecretKey))
            return "Supabase:SecretKey is missing. Store it with 'dotnet user-secrets set \"Supabase:SecretKey\" \"sb_secret_...\"'.";

        // Skyddar mot att man av misstag lägger in den publika nyckeln (som inte fungerar)
        // eller en legacy-JWT (beslutet är att använda den nya typen av secret key).
        if (!SecretKey.StartsWith("sb_secret_", StringComparison.Ordinal))
            return "Supabase:SecretKey must be a Supabase secret key (sb_secret_...).";

        if (!BucketPattern().IsMatch(KnowledgeBucket))
            return "Supabase:KnowledgeBucket is not a valid bucket id.";

        return null;
    }
}
