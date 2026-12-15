namespace NodiaApi.Models;

/// <summary>
/// Filtyper som stöds. Lagras som gemener ("pdf", "docx", "txt") i databasen, där en
/// CHECK-constraint stoppar alla andra värden och kräver matchande content_type.
/// </summary>
public enum DocumentFileType
{
    Pdf,
    Docx,
    Txt,
}
