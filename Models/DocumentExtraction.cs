using NodiaApi.Extraction;

namespace NodiaApi.Models;

/// <summary>
/// En körning av produktextraktion på ett dokument: AI:ns förslag, granskarens korrigerade
/// version och vem som godkände. Ett dokument kan ha flera extraktioner (historik).
///
/// <see cref="CompanyId"/>, <see cref="KnowledgeBaseId"/> och <see cref="DocumentId"/> hör
/// alltid ihop: den sammansatta främmande nyckeln mot knowledge_documents
/// (id, knowledge_base_id, company_id) gör det omöjligt att koppla en extraktion till ett
/// dokument i en annan kunskapsbas eller ett annat företag.
///
/// Databasen har CHECK-regler som kopplar ihop <see cref="Status"/> och kolumnerna, t.ex.
/// att Failed kräver en <see cref="ErrorCode"/> och att Approved kräver granskad data.
/// </summary>
public class DocumentExtraction
{
    public Guid Id { get; set; }

    public Guid CompanyId { get; set; }

    public Guid KnowledgeBaseId { get; set; }

    public Guid DocumentId { get; set; }

    public ExtractionStatus Status { get; set; }

    /// <summary>Satt om och endast om <see cref="Status"/> är <see cref="ExtractionStatus.Failed"/>.</summary>
    public ExtractionErrorCode? ErrorCode { get; set; }

    /// <summary>
    /// AI:ns förslag, städat av <see cref="ProductDataValidator"/>. Ändras aldrig efter att det
    /// sparats – det är spårbarheten för "vad sa AI:n?".
    /// </summary>
    public ProductData? AiResult { get; set; }

    /// <summary>
    /// Validatorns problem och varningar för <see cref="AiResult"/>. Sparas eftersom varningen
    /// "finns inte i dokumentet" bara kan räknas ut när dokumenttexten finns – och den sparas inte.
    /// </summary>
    public IReadOnlyList<ProductFieldIssue>? AiIssues { get; set; }

    /// <summary>Granskarens korrigerade version. Det är den som godkänns.</summary>
    public ProductData? ReviewedData { get; set; }

    /// <summary>Version av produktschemat (<see cref="ProductDataLimits.SchemaVersion"/>).</summary>
    public int SchemaVersion { get; set; }

    /// <summary>T.ex. "gemini" eller "azure-openai". null om AI-steget aldrig nåddes.</summary>
    public string? AiProvider { get; set; }

    /// <summary>Exakt modell-id som gav resultatet. null om AI-steget aldrig nåddes.</summary>
    public string? AiModel { get; set; }

    /// <summary>Version av prompten, så att resultat kan jämföras när prompten ändras.</summary>
    public int? PromptVersion { get; set; }

    // Felsökning och kostnadsuppföljning – själva dokumenttexten sparas aldrig.
    public int? PageCount { get; set; }
    public int? TextCharCount { get; set; }
    public int? InputTokens { get; set; }
    public int? OutputTokens { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>När extraktionen blev klar (lyckad eller misslyckad). null medan den pågår.</summary>
    public DateTimeOffset? CompletedAt { get; set; }

    public DateTimeOffset? ReviewedAt { get; set; }

    public DateTimeOffset? ApprovedAt { get; set; }

    // Supabase Auth-användare. Endast historik – ger INGEN behörighet. Blir null om
    // användaren raderas, därför krävs aldrig *By-kolumnerna av CHECK-reglerna (bara *At).
    public Guid? CreatedBy { get; set; }
    public Guid? ReviewedBy { get; set; }
    public Guid? ApprovedBy { get; set; }

    /// <summary>
    /// Postgres systemkolumn xmin, som ändras vid varje uppdatering. EF använder den som
    /// concurrency-token: två granskare kan inte skriva över varandra utan att märka det.
    /// </summary>
    public uint Version { get; set; }

    public KnowledgeDocument Document { get; set; } = null!;
}
