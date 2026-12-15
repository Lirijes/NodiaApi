using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NodiaApi.Auth;
using NodiaApi.Data;
using NodiaApi.Knowledge;
using NodiaApi.Models;
using NodiaApi.Storage;

namespace NodiaApi.Controllers;

/// <summary>
/// Dokument i en kunskapsbas: lista, ladda upp, ladda ned och ta bort.
///
/// Säkerhetsregler:
/// - [CompanyMember] på varje action: icke-medlemmar får 404. Ta bort kräver Owner (annars 403).
/// - Alla frågor går via <see cref="KnowledgeQueries"/>: företag, kunskapsbas OCH medlemskap
///   måste stämma. Ett dokument nås aldrig via ett annat företag eller en annan kunskapsbas.
/// - Filen valideras på innehåll (inte på klientens Content-Type) och MIME-typen sätts av servern.
/// - Lagringsvägen byggs bara av id:n och lämnar aldrig backend. Fel från lagringen loggas men
///   visas aldrig för klienten.
/// </summary>
[ApiController]
[Route("api/companies/{companyId:guid}/knowledge-bases/{knowledgeBaseId:guid}/documents")]
[Authorize]
public class KnowledgeDocumentsController(
    AppDbContext db,
    IDocumentStorage storage,
    ILogger<KnowledgeDocumentsController> logger) : ControllerBase
{
    public const string FileFieldName = "file";

    // GET …/documents – nyast först.
    [HttpGet]
    [CompanyMember]
    public async Task<ActionResult<IReadOnlyList<DocumentResponse>>> List(
        Guid companyId, Guid knowledgeBaseId, CancellationToken ct)
    {
        var userId = User.GetUserId();
        if (!await KnowledgeBaseExistsAsync(companyId, knowledgeBaseId, userId, ct))
            return NotFound();

        var documents = await db.VisibleDocuments(companyId, knowledgeBaseId, userId)
            .OrderByDescending(d => d.CreatedAt)
            .ThenBy(d => d.Id)
            .Select(d => new DocumentResponse(d.Id, d.FileName, d.FileType, d.SizeBytes, d.CreatedAt))
            .ToListAsync(ct);

        return Ok(documents);
    }

    // POST …/documents – multipart/form-data med exakt en fil i fältet "file". Alla medlemmar.
    [HttpPost]
    [CompanyMember]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(DocumentUploadLimits.MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = DocumentUploadLimits.MaxFileBytes, ValueCountLimit = 16)]
    [DisableFormValueModelBinding]
    public async Task<ActionResult<DocumentResponse>> Upload(Guid companyId, Guid knowledgeBaseId, CancellationToken ct)
    {
        var userId = User.GetUserId();
        if (!await KnowledgeBaseExistsAsync(companyId, knowledgeBaseId, userId, ct))
            return NotFound();

        // Avvisa för stora requests innan något läses in.
        if (Request.ContentLength > DocumentUploadLimits.MaxRequestBytes)
            return FileTooLarge();

        // Formuläret läses manuellt (inte via model binding) för att kunna ge rätt svar
        // på för stora eller trasiga uppladdningar.
        IFormCollection form;
        try
        {
            form = await Request.ReadFormAsync(ct);
        }
        catch (InvalidDataException ex) when (ex.Message.Contains("limit", StringComparison.OrdinalIgnoreCase))
        {
            return FileTooLarge();
        }
        catch (InvalidDataException)
        {
            return FileError("The upload could not be read.");
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return FileTooLarge();
        }

        if (form.Files.Count != 1 || form.Files[0].Name != FileFieldName)
            return FileError($"Upload exactly one file in the '{FileFieldName}' field.");

        var file = form.Files[0];
        if (file.Length == 0)
            return FileError("The file is empty.");
        if (file.Length > DocumentUploadLimits.MaxFileBytes)
            return FileTooLarge();

        var fileName = DocumentFileName.Sanitize(file.FileName);
        if (DocumentContentValidator.FileTypeFromExtension(fileName) is not { } fileType)
            return FileError("Only PDF, DOCX and TXT files are supported.");

        await using var content = file.OpenReadStream();
        if (DocumentContentValidator.Validate(content, fileType) is { } contentError)
            return FileError(contentError);
        content.Position = 0;

        // Id:t skapas här eftersom det ingår i lagringsvägen. Allt annat sätts av servern.
        var document = new KnowledgeDocument
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            KnowledgeBaseId = knowledgeBaseId,
            FileName = fileName,
            FileType = fileType,
            ContentType = DocumentContentValidator.ContentTypeFor(fileType),
            SizeBytes = file.Length,
            StoragePath = "",
            UploadedBy = userId,
        };
        document.StoragePath = KnowledgeDocument.BuildStoragePath(companyId, knowledgeBaseId, document.Id);

        // 1) Filen först. Misslyckas den finns ingen databasrad som pekar på en saknad fil.
        try
        {
            await storage.UploadAsync(document.StoragePath, content, document.ContentType, ct);
        }
        catch (DocumentStorageException ex)
        {
            logger.LogError(ex, "Storing document {DocumentId} failed.", document.Id);
            return StorageUnavailable();
        }

        // 2) Sedan raden. Misslyckas den tas filen bort igen, så att inget föräldralöst objekt blir kvar.
        db.KnowledgeDocuments.Add(document);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            await DeleteFromStorageAsync(document.StoragePath, document.Id);

            if (IsConstraintViolation(ex, PostgresErrorCodes.ForeignKeyViolation, "fk_knowledge_documents_knowledge_bases"))
                return NotFound(); // kunskapsbasen togs bort under tiden
            if (IsConstraintViolation(ex, PostgresErrorCodes.ForeignKeyViolation, "fk_knowledge_documents_auth_users_uploaded_by"))
                return Unauthorized(); // användaren har raderats i Supabase Auth
            throw;
        }

        var response = new DocumentResponse(
            document.Id, document.FileName, document.FileType, document.SizeBytes, document.CreatedAt);
        return CreatedAtAction(nameof(Download), new { companyId, knowledgeBaseId, documentId = document.Id }, response);
    }

    // GET …/documents/{documentId}/content – strömmar filen via backend. Alla medlemmar.
    [HttpGet("{documentId:guid}/content")]
    [CompanyMember]
    public async Task<IActionResult> Download(Guid companyId, Guid knowledgeBaseId, Guid documentId, CancellationToken ct)
    {
        var document = await db.VisibleDocuments(companyId, knowledgeBaseId, User.GetUserId())
            .Where(d => d.Id == documentId)
            .Select(d => new { d.FileName, d.ContentType, d.StoragePath })
            .FirstOrDefaultAsync(ct);
        if (document is null)
            return NotFound();

        Stream? stream;
        try
        {
            stream = await storage.OpenReadAsync(document.StoragePath, ct);
        }
        catch (DocumentStorageException ex)
        {
            logger.LogError(ex, "Reading document {DocumentId} from storage failed.", documentId);
            return StorageUnavailable();
        }

        if (stream is null)
        {
            logger.LogWarning("Document {DocumentId} has no file in storage.", documentId);
            return NotFound();
        }

        // Alltid som bilaga: webbläsaren ska spara filen, inte tolka eller köra den.
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.CacheControl = "private, no-store";
        Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";

        var contentType = document.ContentType == DocumentContentValidator.TxtContentType
            ? "text/plain; charset=utf-8"
            : document.ContentType;

        // FileStreamResult stänger strömmen. fileDownloadName ger Content-Disposition: attachment
        // med korrekt kodat filnamn (filename*), även för å/ä/ö.
        return File(stream, contentType, document.FileName);
    }

    // DELETE …/documents/{documentId} – endast Owner.
    [HttpDelete("{documentId:guid}")]
    [CompanyMember(CompanyRole.Owner)]
    public async Task<IActionResult> Delete(Guid companyId, Guid knowledgeBaseId, Guid documentId, CancellationToken ct)
    {
        var userId = User.GetUserId();

        // Försvar på djupet: rollen kontrolleras även i frågan, inte bara i filtret.
        var ownedDocument = db.VisibleDocuments(companyId, knowledgeBaseId, userId)
            .Where(d => d.Id == documentId &&
                        d.KnowledgeBase.Company.Memberships.Any(m => m.UserId == userId && m.Role == CompanyRole.Owner));

        var storagePath = await ownedDocument.Select(d => d.StoragePath).FirstOrDefaultAsync(ct);
        if (storagePath is null)
            return NotFound();

        // 1) Raden först: dokumentet försvinner direkt för alla användare.
        if (await ownedDocument.ExecuteDeleteAsync(ct) == 0)
            return NotFound(); // togs bort av någon annan under tiden

        // 2) Sedan filen. Misslyckas det blir ett privat, oåtkomligt objekt kvar – det loggas.
        await DeleteFromStorageAsync(storagePath, documentId);
        return NoContent();
    }

    // ------------------------------------------------------------------ helpers

    private Task<bool> KnowledgeBaseExistsAsync(Guid companyId, Guid knowledgeBaseId, Guid userId, CancellationToken ct) =>
        db.VisibleKnowledgeBases(companyId, userId).AnyAsync(kb => kb.Id == knowledgeBaseId, ct);

    /// <summary>Tar bort en fil utan att låta ett fel avbryta anropet. Körs även om klienten har kopplat ner.</summary>
    private async Task DeleteFromStorageAsync(string storagePath, Guid documentId)
    {
        try
        {
            await storage.DeleteAsync(storagePath, CancellationToken.None);
        }
        catch (DocumentStorageException ex)
        {
            logger.LogWarning(ex, "File for document {DocumentId} could not be removed from storage.", documentId);
        }
    }

    private ActionResult FileError(string message)
    {
        ModelState.AddModelError(FileFieldName, message);
        return ValidationProblem(ModelState);
    }

    private ObjectResult FileTooLarge() => Problem(
        statusCode: StatusCodes.Status413PayloadTooLarge,
        title: $"The file is larger than {DocumentUploadLimits.MaxFileBytes / (1024 * 1024)} MB.");

    private ObjectResult StorageUnavailable() => Problem(
        statusCode: StatusCodes.Status503ServiceUnavailable,
        title: "The document storage is temporarily unavailable. Please try again.");

    private static bool IsConstraintViolation(Exception ex, string sqlState, string constraintName) =>
        ex is DbUpdateException { InnerException: PostgresException pg } &&
        pg.SqlState == sqlState && pg.ConstraintName == constraintName;
}

/// <summary>Ett dokument som klienten får se. Innehåller medvetet ingen lagringsväg.</summary>
public record DocumentResponse(
    Guid Id, string FileName, DocumentFileType FileType, long SizeBytes, DateTimeOffset UploadedAt);
