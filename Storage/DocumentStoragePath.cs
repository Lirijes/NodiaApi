using System.Text.RegularExpressions;

namespace NodiaApi.Storage;

/// <summary>
/// Kontroll av lagringsvägar: exakt "{uuid}/{uuid}/{uuid}" i gemener – samma format som
/// databasens CHECK-constraint ck_knowledge_documents_storage_path kräver. Inga "..",
/// inga extra segment, inga tecken som behöver URL-kodas.
/// </summary>
public static partial class DocumentStoragePath
{
    [GeneratedRegex(
        "^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}" +
        "/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}" +
        "/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$",
        RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    public static bool IsValid(string? storagePath) => storagePath is not null && Pattern().IsMatch(storagePath);

    /// <exception cref="ArgumentException">Om vägen inte har rätt format (ett programmeringsfel).</exception>
    public static void EnsureValid(string? storagePath)
    {
        // Själva värdet tas medvetet inte med i felmeddelandet.
        if (!IsValid(storagePath))
            throw new ArgumentException("Invalid document storage path.", nameof(storagePath));
    }
}
