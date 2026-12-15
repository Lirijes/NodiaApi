using NodiaApi.Models;

namespace NodiaApi.Data;

/// <summary>
/// De enda tillåtna utgångspunkterna för frågor mot Knowledge-tabellerna.
///
/// [CompanyMember] har redan kontrollerat medlemskapet innan en action körs. Villkoren upprepas
/// ändå här (försvar på djupet): en fråga går alltid via företaget i routen OCH den inloggade
/// användarens medlemskap – en rad läses aldrig enbart på sitt id.
/// </summary>
public static class KnowledgeQueries
{
    /// <summary>Kunskapsbaser i <paramref name="companyId"/> som användaren är medlem i.</summary>
    public static IQueryable<KnowledgeBase> VisibleKnowledgeBases(this AppDbContext db, Guid companyId, Guid userId) =>
        db.KnowledgeBases.Where(kb =>
            kb.CompanyId == companyId &&
            kb.Company.Memberships.Any(m => m.UserId == userId));

    /// <summary>
    /// Dokument i kunskapsbasen <paramref name="knowledgeBaseId"/> i <paramref name="companyId"/>.
    /// Både företag och kunskapsbas måste stämma – ett dokument nås aldrig via en annan
    /// kunskapsbas eller ett annat företag än det det tillhör.
    /// </summary>
    public static IQueryable<KnowledgeDocument> VisibleDocuments(
        this AppDbContext db, Guid companyId, Guid knowledgeBaseId, Guid userId) =>
        db.KnowledgeDocuments.Where(d =>
            d.CompanyId == companyId &&
            d.KnowledgeBaseId == knowledgeBaseId &&
            d.KnowledgeBase.Company.Memberships.Any(m => m.UserId == userId));
}
