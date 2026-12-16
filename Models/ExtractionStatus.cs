namespace NodiaApi.Models;

/// <summary>
/// Var en extraktion befinner sig. Lagras i snake_case ("needs_review") i databasen, där en
/// CHECK-constraint stoppar alla andra värden och kräver att rätt kolumner är ifyllda.
///
///   Processing ──► NeedsReview ──► Approved
///        └───────► Failed
/// </summary>
public enum ExtractionStatus
{
    /// <summary>Pågår. Högst en per dokument (partiellt unikt index).</summary>
    Processing,

    /// <summary>AI:ns förslag finns och väntar på granskning och godkännande.</summary>
    NeedsReview,

    /// <summary>Godkänd av en Owner och låst. Högst en per dokument (partiellt unikt index).</summary>
    Approved,

    /// <summary>Misslyckades – orsaken står i <see cref="DocumentExtraction.ErrorCode"/>.</summary>
    Failed,
}
