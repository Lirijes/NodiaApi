using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodiaApi.Controllers;
using NodiaApi.Data;
using NodiaApi.Knowledge;
using NodiaApi.Models;
using NodiaApi.Tests.Infrastructure;
using static NodiaApi.Tests.CompaniesTests;
using static NodiaApi.Tests.KnowledgeBasesTests;

namespace NodiaApi.Tests;

/// <summary>Lista, ladda upp, ladda ned och ta bort dokument – samt validering och lagringsfel.</summary>
[Collection(ApiCollection.Name)]
public class KnowledgeDocumentsTests(NodiaApiFactory factory)
{
    // ------------------------------------------------------------------ upload

    public static TheoryData<string, byte[], DocumentFileType, string> ValidFiles => new()
    {
        { "Årsrapport 2026.pdf", TestDocuments.Pdf(), DocumentFileType.Pdf, "application/pdf" },
        { "Avtal.docx", TestDocuments.Docx(), DocumentFileType.Docx, DocumentContentValidator.DocxContentType },
        { "Anteckningar.TXT", TestDocuments.Txt("Hej åäö"), DocumentFileType.Txt, "text/plain" },
    };

    [Theory]
    [MemberData(nameof(ValidFiles))]
    public async Task Upload_stores_the_file_and_returns_201(
        string fileName, byte[] bytes, DocumentFileType type, string expectedContentType)
    {
        var (userId, client, companyId, kbId) = await CreateKnowledgeBaseWithOwnerAsync();

        // Klienten påstår en annan typ – servern bestämmer själv utifrån innehållet.
        var response = await client.PostAsync(DocumentsPath(companyId, kbId), FileForm(bytes, fileName, "text/html"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<DocumentResponse>(NodiaApiFactory.Json))!;
        Assert.Equal(fileName, body.FileName);
        Assert.Equal(type, body.FileType);
        Assert.Equal(bytes.Length, body.SizeBytes);
        Assert.Equal($"{DocumentsPath(companyId, kbId)}/{body.Id}/content", response.Headers.Location?.AbsolutePath);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var stored = await db.KnowledgeDocuments.SingleAsync(d => d.Id == body.Id);
        Assert.Equal(companyId, stored.CompanyId);
        Assert.Equal(kbId, stored.KnowledgeBaseId);
        Assert.Equal(userId, stored.UploadedBy);
        Assert.Equal(expectedContentType, stored.ContentType);
        Assert.Equal(KnowledgeDocument.BuildStoragePath(companyId, kbId, body.Id), stored.StoragePath);

        var file = factory.Storage.Get(stored.StoragePath);
        Assert.NotNull(file);
        Assert.Equal(bytes, file.Content);
        Assert.Equal(expectedContentType, file.ContentType);
    }

    [Fact]
    public async Task Upload_response_never_contains_the_storage_path()
    {
        var (_, client, companyId, kbId) = await CreateKnowledgeBaseWithOwnerAsync();

        var response = await client.PostAsync(DocumentsPath(companyId, kbId), FileForm(TestDocuments.Pdf(), "a.pdf"));
        var json = await response.Content.ReadAsStringAsync();
        var list = await client.GetStringAsync(DocumentsPath(companyId, kbId));

        foreach (var text in new[] { json, list })
        {
            Assert.DoesNotContain("storage", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(companyId.ToString(), text);
            Assert.DoesNotContain(kbId.ToString(), text);
        }
    }

    [Fact]
    public async Task Upload_sanitizes_the_file_name()
    {
        var (_, client, companyId, kbId) = await CreateKnowledgeBaseWithOwnerAsync();

        var document = await UploadAsync(client, companyId, kbId, TestDocuments.Txt(), "../../secret‮/  notes.txt");

        Assert.Equal("notes.txt", document.FileName);
    }

    [Fact]
    public async Task A_plain_member_can_upload_list_and_download()
    {
        var (_, _, companyId, kbId) = await CreateKnowledgeBaseWithOwnerAsync();
        var (memberId, member) = await factory.CreateUserClientAsync();
        await AddMemberAsync(factory, companyId, memberId);

        var uploaded = await UploadAsync(member, companyId, kbId, TestDocuments.Pdf(), "member.pdf");
        var list = await member.GetFromJsonAsync<List<DocumentResponse>>(DocumentsPath(companyId, kbId), NodiaApiFactory.Json);
        var download = await member.GetAsync($"{DocumentsPath(companyId, kbId)}/{uploaded.Id}/content");

        Assert.Equal([uploaded.Id], list!.Select(d => d.Id));
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
    }

    [Fact]
    public async Task Uploaded_documents_are_counted_on_the_knowledge_base()
    {
        var (_, client, companyId, kbId) = await CreateKnowledgeBaseWithOwnerAsync();
        await UploadAsync(client, companyId, kbId, TestDocuments.Pdf(), "a.pdf");
        await UploadAsync(client, companyId, kbId, TestDocuments.Txt(), "b.txt");

        var kb = await client.GetFromJsonAsync<KnowledgeBaseResponse>($"{BasePath(companyId)}/{kbId}", NodiaApiFactory.Json);

        Assert.Equal(2, kb!.DocumentCount);
    }

    // ------------------------------------------------------------------ upload validation

    public static TheoryData<string, byte[], string> RejectedFiles => new()
    {
        { "empty.pdf", [], "empty" },
        { "image.png", [0x89, 0x50, 0x4E, 0x47], "Only PDF, DOCX and TXT" },
        { "old.doc", [0xD0, 0xCF, 0x11, 0xE0], "Only PDF, DOCX and TXT" },
        { "setup.exe", "MZ"u8.ToArray(), "Only PDF, DOCX and TXT" },
        { "noextension", TestDocuments.Txt(), "Only PDF, DOCX and TXT" },
        { "invoice.pdf.exe", "MZ"u8.ToArray(), "Only PDF, DOCX and TXT" },
        { "malware.pdf", "MZ\x90\0 not a pdf"u8.ToArray(), "not a valid PDF" },
        { "page.pdf", "<html><script>alert(1)</script>"u8.ToArray(), "not a valid PDF" },
        { "renamed.docx", TestDocuments.Pdf(), "not a valid Word" },
        { "macro.docx", TestDocuments.Docx(contentTypesXml: TestDocuments.ContentTypesXml(
            "application/vnd.ms-word.document.macroEnabled.main+xml")), "macros" },
        { "binary.txt", [0x48, 0x00, 0x01, 0x02], "UTF-8" },
        { "latin1.txt", [0x48, 0xE5, 0x6A], "UTF-8" },
    };

    [Theory]
    [MemberData(nameof(RejectedFiles))]
    public async Task Invalid_files_are_rejected_with_400_and_nothing_is_stored(string fileName, byte[] bytes, string message)
    {
        var (_, client, companyId, kbId) = await CreateKnowledgeBaseWithOwnerAsync();

        var response = await client.PostAsync(DocumentsPath(companyId, kbId), FileForm(bytes, fileName, "application/pdf"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(message, await response.Content.ReadAsStringAsync());
        await AssertNothingStoredAsync(companyId);
    }

    [Fact]
    public async Task Docx_zip_bomb_is_rejected_and_not_stored()
    {
        var (_, client, companyId, kbId) = await CreateKnowledgeBaseWithOwnerAsync();
        var bomb = TestDocuments.Docx(zip => TestDocuments.AddZeros(zip, "word/media/bomb.bin", 50L * 1024 * 1024));

        var response = await client.PostAsync(DocumentsPath(companyId, kbId), FileForm(bomb, "bomb.docx"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertNothingStoredAsync(companyId);
    }

    [Fact]
    public async Task File_of_exactly_25_mb_is_accepted()
    {
        var (_, client, companyId, kbId) = await CreateKnowledgeBaseWithOwnerAsync();
        var bytes = new byte[DocumentUploadLimits.MaxFileBytes];
        bytes.AsSpan().Fill((byte)'a');

        var document = await UploadAsync(client, companyId, kbId, bytes, "big.txt");

        Assert.Equal(DocumentUploadLimits.MaxFileBytes, document.SizeBytes);
    }

    [Theory]
    [InlineData(DocumentUploadLimits.MaxFileBytes + 1)]               // stoppas av multipart-gränsen
    [InlineData(DocumentUploadLimits.MaxRequestBytes + 1024 * 1024)]  // stoppas redan på Content-Length
    public async Task File_larger_than_25_mb_is_rejected_with_413(long size)
    {
        var (_, client, companyId, kbId) = await CreateKnowledgeBaseWithOwnerAsync();
        var bytes = new byte[size];
        bytes.AsSpan().Fill((byte)'a');

        var response = await client.PostAsync(DocumentsPath(companyId, kbId), FileForm(bytes, "huge.txt"));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Contains("25 MB", await response.Content.ReadAsStringAsync());
        await AssertNothingStoredAsync(companyId);
    }

    [Fact]
    public async Task Upload_requires_exactly_one_file_in_the_file_field()
    {
        var (_, client, companyId, kbId) = await CreateKnowledgeBaseWithOwnerAsync();
        var path = DocumentsPath(companyId, kbId);

        var wrongField = await client.PostAsync(path, FileForm(TestDocuments.Pdf(), "a.pdf", field: "document"));

        var twoFiles = FileForm(TestDocuments.Pdf(), "a.pdf");
        twoFiles.Add(new ByteArrayContent(TestDocuments.Pdf()), "file", "b.pdf");
        var two = await client.PostAsync(path, twoFiles);

        var noFile = new MultipartFormDataContent { { new StringContent("x"), "note" } };
        var none = await client.PostAsync(path, noFile);

        Assert.Equal(HttpStatusCode.BadRequest, wrongField.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, two.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
        await AssertNothingStoredAsync(companyId);
    }

    [Fact]
    public async Task Upload_requires_multipart_form_data()
    {
        var (_, client, companyId, kbId) = await CreateKnowledgeBaseWithOwnerAsync();

        var response = await client.PostAsJsonAsync(DocumentsPath(companyId, kbId), new { file = "JVBERi0=" });

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Fact]
    public async Task Upload_to_unknown_knowledge_base_gives_404()
    {
        var (_, client, companyId, _) = await CreateKnowledgeBaseWithOwnerAsync();

        var response = await client.PostAsync(DocumentsPath(companyId, Guid.NewGuid()), FileForm(TestDocuments.Pdf(), "a.pdf"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        await AssertNothingStoredAsync(companyId);
    }

    // ------------------------------------------------------------------ list

    [Fact]
    public async Task List_returns_the_documents_newest_first()
    {
        var (_, client, companyId, kbId) = await CreateKnowledgeBaseWithOwnerAsync();
        var first = await UploadAsync(client, companyId, kbId, TestDocuments.Pdf(), "first.pdf");
        var second = await UploadAsync(client, companyId, kbId, TestDocuments.Txt("abc"), "second.txt");

        var list = (await client.GetFromJsonAsync<List<DocumentResponse>>(DocumentsPath(companyId, kbId), NodiaApiFactory.Json))!;

        Assert.Equal([second.Id, first.Id], list.Select(d => d.Id));
        Assert.Equal(second, list[0]);
    }

    [Fact]
    public async Task List_serializes_file_type_as_lowercase_and_uses_uploaded_at()
    {
        var (_, client, companyId, kbId) = await CreateKnowledgeBaseWithOwnerAsync();
        await UploadAsync(client, companyId, kbId, TestDocuments.Docx(), "a.docx");

        var json = await client.GetStringAsync(DocumentsPath(companyId, kbId));

        Assert.Contains("\"fileType\":\"docx\"", json);
        Assert.Contains("\"uploadedAt\":", json);
        Assert.Contains("\"sizeBytes\":", json);
    }

    [Fact]
    public async Task List_is_empty_for_a_new_knowledge_base_and_404_for_an_unknown_one()
    {
        var (_, client, companyId, kbId) = await CreateKnowledgeBaseWithOwnerAsync();

        var list = await client.GetFromJsonAsync<List<DocumentResponse>>(DocumentsPath(companyId, kbId), NodiaApiFactory.Json);
        var unknown = await client.GetAsync(DocumentsPath(companyId, Guid.NewGuid()));

        Assert.Empty(list!);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    // ------------------------------------------------------------------ download

    [Fact]
    public async Task Download_streams_the_file_as_an_attachment_with_safe_headers()
    {
        var (_, client, companyId, kbId) = await CreateKnowledgeBaseWithOwnerAsync();
        var bytes = TestDocuments.Pdf("download me");
        var document = await UploadAsync(client, companyId, kbId, bytes, "Rapport åäö.pdf");

        var response = await client.GetAsync($"{DocumentsPath(companyId, kbId)}/{document.Id}/content");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(bytes, await response.Content.ReadAsByteArrayAsync());
        Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("Rapport åäö.pdf", response.Content.Headers.ContentDisposition?.FileNameStar);
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Contains("sandbox", Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.True(response.Headers.CacheControl?.Private);
    }

    [Fact]
    public async Task Download_of_text_declares_utf8()
    {
        var (_, client, companyId, kbId) = await CreateKnowledgeBaseWithOwnerAsync();
        var document = await UploadAsync(client, companyId, kbId, TestDocuments.Txt("åäö"), "a.txt");

        var response = await client.GetAsync($"{DocumentsPath(companyId, kbId)}/{document.Id}/content");

        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("utf-8", response.Content.Headers.ContentType?.CharSet);
    }

    [Fact]
    public async Task Download_of_unknown_document_gives_404()
    {
        var (_, client, companyId, kbId) = await CreateKnowledgeBaseWithOwnerAsync();

        var response = await client.GetAsync($"{DocumentsPath(companyId, kbId)}/{Guid.NewGuid()}/content");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Download_gives_404_when_the_file_is_missing_in_storage()
    {
        var (_, client, companyId, kbId) = await CreateKnowledgeBaseWithOwnerAsync();
        var document = await UploadAsync(client, companyId, kbId, TestDocuments.Pdf(), "a.pdf");
        await factory.Storage.DeleteAsync(KnowledgeDocument.BuildStoragePath(companyId, kbId, document.Id), default);

        var response = await client.GetAsync($"{DocumentsPath(companyId, kbId)}/{document.Id}/content");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ------------------------------------------------------------------ delete

    [Fact]
    public async Task Owner_can_delete_a_document_from_database_and_storage()
    {
        var (_, client, companyId, kbId) = await CreateKnowledgeBaseWithOwnerAsync();
        var document = await UploadAsync(client, companyId, kbId, TestDocuments.Pdf(), "a.pdf");
        var path = KnowledgeDocument.BuildStoragePath(companyId, kbId, document.Id);

        var response = await client.DeleteAsync($"{DocumentsPath(companyId, kbId)}/{document.Id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.False(factory.Storage.Contains(path));
        var list = await client.GetFromJsonAsync<List<DocumentResponse>>(DocumentsPath(companyId, kbId), NodiaApiFactory.Json);
        Assert.Empty(list!);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync($"{DocumentsPath(companyId, kbId)}/{document.Id}/content")).StatusCode);
    }

    [Fact]
    public async Task Deleting_twice_or_an_unknown_document_gives_404()
    {
        var (_, client, companyId, kbId) = await CreateKnowledgeBaseWithOwnerAsync();
        var document = await UploadAsync(client, companyId, kbId, TestDocuments.Pdf(), "a.pdf");

        await client.DeleteAsync($"{DocumentsPath(companyId, kbId)}/{document.Id}");
        var again = await client.DeleteAsync($"{DocumentsPath(companyId, kbId)}/{document.Id}");
        var unknown = await client.DeleteAsync($"{DocumentsPath(companyId, kbId)}/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task A_plain_member_cannot_delete_documents()
    {
        var (_, owner, companyId, kbId) = await CreateKnowledgeBaseWithOwnerAsync();
        var (memberId, member) = await factory.CreateUserClientAsync();
        await AddMemberAsync(factory, companyId, memberId);
        var document = await UploadAsync(member, companyId, kbId, TestDocuments.Pdf(), "mine.pdf");

        // Även medlemmen som laddade upp filen får 403 – borttagning kräver Owner.
        var response = await member.DeleteAsync($"{DocumentsPath(companyId, kbId)}/{document.Id}");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.True(factory.Storage.Contains(KnowledgeDocument.BuildStoragePath(companyId, kbId, document.Id)));
        var list = await owner.GetFromJsonAsync<List<DocumentResponse>>(DocumentsPath(companyId, kbId), NodiaApiFactory.Json);
        Assert.Equal([document.Id], list!.Select(d => d.Id));
    }

    // ------------------------------------------------------------------ storage failures

    [Fact]
    public async Task Storage_failure_on_upload_gives_503_and_no_database_row()
    {
        var (_, client, companyId, kbId) = await CreateKnowledgeBaseWithOwnerAsync();

        var response = await WithFailingStorage("upload", () =>
            client.PostAsync(DocumentsPath(companyId, kbId), FileForm(TestDocuments.Pdf(), "a.pdf")));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.DoesNotContain("storage/v1", await response.Content.ReadAsStringAsync());
        await AssertNothingStoredAsync(companyId);
    }

    [Fact]
    public async Task Storage_failure_on_download_gives_503()
    {
        var (_, client, companyId, kbId) = await CreateKnowledgeBaseWithOwnerAsync();
        var document = await UploadAsync(client, companyId, kbId, TestDocuments.Pdf(), "a.pdf");

        var response = await WithFailingStorage("download", () =>
            client.GetAsync($"{DocumentsPath(companyId, kbId)}/{document.Id}/content"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task Storage_failure_on_delete_still_removes_the_document_for_users()
    {
        var (_, client, companyId, kbId) = await CreateKnowledgeBaseWithOwnerAsync();
        var document = await UploadAsync(client, companyId, kbId, TestDocuments.Pdf(), "a.pdf");

        var response = await WithFailingStorage("delete", () =>
            client.DeleteAsync($"{DocumentsPath(companyId, kbId)}/{document.Id}"));

        // Raden är borta (dokumentet finns inte längre för någon); filen blir ett loggat, privat objekt.
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var list = await client.GetFromJsonAsync<List<DocumentResponse>>(DocumentsPath(companyId, kbId), NodiaApiFactory.Json);
        Assert.Empty(list!);
    }

    // ------------------------------------------------------------------ helpers

    internal static string DocumentsPath(Guid companyId, Guid knowledgeBaseId) =>
        $"{BasePath(companyId)}/{knowledgeBaseId}/documents";

    internal static MultipartFormDataContent FileForm(
        byte[] bytes, string fileName, string contentType = "application/octet-stream", string field = "file")
    {
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        return new MultipartFormDataContent { { file, field, fileName } };
    }

    internal static async Task<DocumentResponse> UploadAsync(
        HttpClient client, Guid companyId, Guid knowledgeBaseId, byte[] bytes, string fileName)
    {
        var response = await client.PostAsync(DocumentsPath(companyId, knowledgeBaseId), FileForm(bytes, fileName));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<DocumentResponse>(NodiaApiFactory.Json))!;
    }

    private async Task<(Guid UserId, HttpClient Client, Guid CompanyId, Guid KnowledgeBaseId)> CreateKnowledgeBaseWithOwnerAsync()
    {
        var (userId, client) = await factory.CreateUserClientAsync();
        var company = await CreateCompanyAsync(client, "Docs AB");
        var kb = await CreateKnowledgeBaseAsync(client, company.Id, "Docs");
        return (userId, client, company.Id, kb.Id);
    }

    private async Task<T> WithFailingStorage<T>(string operation, Func<Task<T>> action)
    {
        factory.Storage.FailWhen = op => op == operation;
        try
        {
            return await action();
        }
        finally
        {
            factory.Storage.FailWhen = null;
        }
    }

    private async Task AssertNothingStoredAsync(Guid companyId)
    {
        Assert.Empty(factory.Storage.PathsStartingWith($"{companyId}/"));
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.KnowledgeDocuments.AnyAsync(d => d.CompanyId == companyId));
    }
}
