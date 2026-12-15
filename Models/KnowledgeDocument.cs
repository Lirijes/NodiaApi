namespace NodiaApi.Models;

/// <summary>
/// Metadata för ett uppladdat dokument. Själva filen ligger i en privat
/// Supabase Storage-bucket och nås bara via backend.
///
/// <see cref="CompanyId"/> och <see cref="KnowledgeBaseId"/> hör alltid ihop: den
/// sammansatta främmande nyckeln (knowledge_base_id, company_id) mot knowledge_bases
/// gör det omöjligt att koppla ett dokument till en kunskapsbas i ett annat företag.
/// </summary>
public class KnowledgeDocument
{
    public const int FileNameMaxLength = 255;

    public Guid Id { get; set; }

    public Guid CompanyId { get; set; }

    public Guid KnowledgeBaseId { get; set; }

    /// <summary>Sanerat originalfilnamn. Endast för visning – används aldrig i lagringsvägen.</summary>
    public required string FileName { get; set; }

    public DocumentFileType FileType { get; set; }

    /// <summary>MIME-typ som SERVERN har bestämt utifrån den verifierade filtypen.</summary>
    public required string ContentType { get; set; }

    public long SizeBytes { get; set; }

    /// <summary>
    /// Intern objektnyckel i Storage: "{CompanyId}/{KnowledgeBaseId}/{Id}".
    /// Exponeras ALDRIG utanför backend. En CHECK-constraint i databasen
    /// garanterar att den alltid motsvarar radens egna id:n.
    /// </summary>
    public required string StoragePath { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Supabase Auth-användaren som laddade upp. Endast historik; null om användaren raderas.</summary>
    public Guid? UploadedBy { get; set; }

    public KnowledgeBase KnowledgeBase { get; set; } = null!;

    /// <summary>Den enda tillåtna formen på <see cref="StoragePath"/>.</summary>
    public static string BuildStoragePath(Guid companyId, Guid knowledgeBaseId, Guid documentId) =>
        $"{companyId}/{knowledgeBaseId}/{documentId}";
}
