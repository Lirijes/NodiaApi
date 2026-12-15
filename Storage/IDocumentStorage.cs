namespace NodiaApi.Storage;

/// <summary>
/// Privat fillagring för dokument. Det ENDA sättet för API:t att läsa och skriva filer.
///
/// - <c>storagePath</c> ska komma från <see cref="Models.KnowledgeDocument.StoragePath"/>
///   (byggd med <see cref="Models.KnowledgeDocument.BuildStoragePath"/>). Implementationerna
///   avvisar allt annat, så att ett fel i anropande kod aldrig kan nå andra objekt.
/// - Behörighet kontrolleras INTE här – det har anroparen redan gjort mot databasen.
/// - Lagringsvägar och felsvar från lagringstjänsten får aldrig skickas vidare till klienten.
/// </summary>
public interface IDocumentStorage
{
    /// <summary>Lagrar ett nytt objekt. Skriver aldrig över ett befintligt (kastar då).</summary>
    Task UploadAsync(string storagePath, Stream content, string contentType, CancellationToken ct);

    /// <summary>
    /// Öppnar objektet för läsning, eller null om det inte finns.
    /// Anroparen äger strömmen och ska stänga den.
    /// </summary>
    Task<Stream?> OpenReadAsync(string storagePath, CancellationToken ct);

    /// <summary>Tar bort objektet. Idempotent: ett objekt som redan saknas räknas som borttaget.</summary>
    Task DeleteAsync(string storagePath, CancellationToken ct);
}
