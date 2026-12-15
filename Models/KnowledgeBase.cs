namespace NodiaApi.Models;

/// <summary>
/// En kunskapsbas: en namngiven samling dokument som tillhör ETT företag.
/// Får bara läsas och ändras av användare med ett <see cref="CompanyMembership"/> i
/// <see cref="CompanyId"/> – det kontrolleras i API:t, aldrig av klienten.
/// </summary>
public class KnowledgeBase
{
    public const int NameMaxLength = 100;
    public const int DescriptionMaxLength = 1000;

    public Guid Id { get; set; }

    public Guid CompanyId { get; set; }

    public required string Name { get; set; }

    public string? Description { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    /// Supabase Auth-användaren som skapade kunskapsbasen. Endast historik – ger
    /// INGEN behörighet. Blir null om användaren raderas.
    /// </summary>
    public Guid? CreatedBy { get; set; }

    public Company Company { get; set; } = null!;

    public List<KnowledgeDocument> Documents { get; } = [];
}
