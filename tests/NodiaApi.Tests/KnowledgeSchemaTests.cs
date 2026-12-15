using Npgsql;
using NodiaApi.Models;
using NodiaApi.Tests.Infrastructure;
using static NodiaApi.Tests.CompaniesTests;

namespace NodiaApi.Tests;

/// <summary>
/// Databasens egna skydd för Knowledge – körs direkt mot testdatabasen efter den RIKTIGA
/// migrationen och gäller därför oavsett vad API:t gör (försvar på djupet).
/// Rader skrivs som "postgres", precis som backend.
/// </summary>
[Collection(ApiCollection.Name)]
public class KnowledgeSchemaTests(NodiaApiFactory factory)
{
    private const string Pdf = "application/pdf";
    private const string Docx = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    private const string Txt = "text/plain";

    [Fact]
    public async Task A_valid_document_can_be_stored()
    {
        var (_, companyId, kbId) = await CreateCompanyWithKnowledgeBaseAsync();

        foreach (var (type, contentType) in new[] { ("pdf", Pdf), ("docx", Docx), ("txt", Txt) })
        {
            var documentId = Guid.NewGuid();
            await InsertDocumentAsync(documentId, companyId, kbId, type, contentType);

            Assert.Equal(1, await ScalarAsync<long>(
                "select count(*) from public.knowledge_documents where id = @id", ("id", documentId)));
        }
    }

    [Fact]
    public async Task Document_cannot_point_to_a_knowledge_base_in_another_company()
    {
        var (_, _, aliceKbId) = await CreateCompanyWithKnowledgeBaseAsync();
        var (_, bobCompanyId, _) = await CreateCompanyWithKnowledgeBaseAsync();

        // Bobs företag + Alices kunskapsbas: den sammansatta FK:n måste stoppa det.
        var ex = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertDocumentAsync(Guid.NewGuid(), bobCompanyId, aliceKbId, "pdf", Pdf));

        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, ex.SqlState);
        Assert.Equal("fk_knowledge_documents_knowledge_bases", ex.ConstraintName);
    }

    [Fact]
    public async Task Document_company_cannot_be_changed_away_from_its_knowledge_base()
    {
        var (_, companyId, kbId) = await CreateCompanyWithKnowledgeBaseAsync();
        var (_, otherCompanyId, _) = await CreateCompanyWithKnowledgeBaseAsync();
        var documentId = Guid.NewGuid();
        await InsertDocumentAsync(documentId, companyId, kbId, "pdf", Pdf);

        var ex = await Assert.ThrowsAsync<PostgresException>(() => factory.ExecuteSqlAsync(
            "update public.knowledge_documents set company_id = @c where id = @id",
            ("c", otherCompanyId), ("id", documentId)));

        // Antingen FK:n eller lagringsvägens CHECK slår till – båda stoppar flytten.
        Assert.Contains(ex.SqlState, new[] { PostgresErrorCodes.ForeignKeyViolation, PostgresErrorCodes.CheckViolation });
    }

    [Fact]
    public async Task Storage_path_must_match_the_rows_own_ids()
    {
        var (_, companyId, kbId) = await CreateCompanyWithKnowledgeBaseAsync();
        var (_, otherCompanyId, otherKbId) = await CreateCompanyWithKnowledgeBaseAsync();
        var documentId = Guid.NewGuid();

        string[] badPaths =
        [
            KnowledgeDocument.BuildStoragePath(otherCompanyId, otherKbId, documentId), // annat företags mapp
            KnowledgeDocument.BuildStoragePath(companyId, kbId, Guid.NewGuid()),       // annat dokument
            $"{companyId}/{kbId}/../{documentId}",
            $"{companyId}/{kbId}/{documentId}/x",
            $"{companyId}/{kbId}/{documentId}".ToUpperInvariant(),
        ];

        foreach (var path in badPaths)
        {
            var ex = await Assert.ThrowsAsync<PostgresException>(() =>
                InsertDocumentAsync(documentId, companyId, kbId, "pdf", Pdf, storagePath: path));

            Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
            Assert.Equal("ck_knowledge_documents_storage_path", ex.ConstraintName);
        }
    }

    [Fact]
    public async Task Storage_path_format_in_code_matches_the_database()
    {
        // BuildStoragePath (C#) och uuid::text (Postgres) måste ge exakt samma sträng.
        var (_, companyId, kbId) = await CreateCompanyWithKnowledgeBaseAsync();
        var documentId = Guid.NewGuid();

        await InsertDocumentAsync(documentId, companyId, kbId, "txt", Txt,
            storagePath: KnowledgeDocument.BuildStoragePath(companyId, kbId, documentId));
    }

    [Theory]
    [InlineData("pdf", Txt)]
    [InlineData("docx", Pdf)]
    [InlineData("txt", "text/html")]
    [InlineData("exe", "application/octet-stream")]
    [InlineData("doc", "application/msword")]
    public async Task File_type_must_be_supported_and_match_content_type(string fileType, string contentType)
    {
        var (_, companyId, kbId) = await CreateCompanyWithKnowledgeBaseAsync();

        var ex = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertDocumentAsync(Guid.NewGuid(), companyId, kbId, fileType, contentType));

        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
        Assert.Equal("ck_knowledge_documents_file_type_content_type", ex.ConstraintName);
    }

    [Theory]
    [InlineData(0L, null, "ck_knowledge_documents_size_positive")]
    [InlineData(-1L, null, "ck_knowledge_documents_size_positive")]
    [InlineData(10L, "   ", "ck_knowledge_documents_file_name_not_blank")]
    public async Task Document_size_and_file_name_are_validated(long size, string? fileName, string constraint)
    {
        var (_, companyId, kbId) = await CreateCompanyWithKnowledgeBaseAsync();

        var ex = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertDocumentAsync(Guid.NewGuid(), companyId, kbId, "pdf", Pdf, size: size, fileName: fileName));

        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
        Assert.Equal(constraint, ex.ConstraintName);
    }

    [Fact]
    public async Task Knowledge_base_names_are_unique_per_company_ignoring_case()
    {
        var (_, companyId, _) = await CreateCompanyWithKnowledgeBaseAsync();
        var (_, otherCompanyId, _) = await CreateCompanyWithKnowledgeBaseAsync();

        await InsertKnowledgeBaseAsync(companyId, "Policies");

        var ex = await Assert.ThrowsAsync<PostgresException>(() => InsertKnowledgeBaseAsync(companyId, "POLICIES"));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, ex.SqlState);
        Assert.Equal("ux_knowledge_bases_company_id_name", ex.ConstraintName);

        // Samma namn i ett ANNAT företag är tillåtet.
        await InsertKnowledgeBaseAsync(otherCompanyId, "Policies");
    }

    [Theory]
    [InlineData("  ", null, "ck_knowledge_bases_name_not_blank")]
    [InlineData("Handbook", "", "ck_knowledge_bases_description_not_blank")]
    [InlineData("Handbook", "   ", "ck_knowledge_bases_description_not_blank")]
    public async Task Knowledge_base_name_and_description_cannot_be_blank(string name, string? description, string constraint)
    {
        var (_, companyId, _) = await CreateCompanyWithKnowledgeBaseAsync();

        var ex = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertKnowledgeBaseAsync(companyId, name, description));

        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
        Assert.Equal(constraint, ex.ConstraintName);
    }

    [Fact]
    public async Task Deleting_a_knowledge_base_removes_its_documents()
    {
        var (_, companyId, kbId) = await CreateCompanyWithKnowledgeBaseAsync();
        await InsertDocumentAsync(Guid.NewGuid(), companyId, kbId, "pdf", Pdf);

        await factory.ExecuteSqlAsync("delete from public.knowledge_bases where id = @id", ("id", kbId));

        Assert.Equal(0, await ScalarAsync<long>(
            "select count(*) from public.knowledge_documents where knowledge_base_id = @kb", ("kb", kbId)));
    }

    [Fact]
    public async Task Deleting_a_company_removes_its_knowledge_bases_and_documents()
    {
        var (_, companyId, kbId) = await CreateCompanyWithKnowledgeBaseAsync();
        await InsertDocumentAsync(Guid.NewGuid(), companyId, kbId, "pdf", Pdf);

        await factory.ExecuteSqlAsync("delete from public.companies where id = @id", ("id", companyId));

        Assert.Equal(0, await ScalarAsync<long>(
            "select count(*) from public.knowledge_bases where company_id = @c", ("c", companyId)));
        Assert.Equal(0, await ScalarAsync<long>(
            "select count(*) from public.knowledge_documents where company_id = @c", ("c", companyId)));
    }

    [Fact]
    public async Task Deleting_an_auth_user_keeps_knowledge_but_clears_created_by_and_uploaded_by()
    {
        var (userId, companyId, kbId) = await CreateCompanyWithKnowledgeBaseAsync();
        var documentId = Guid.NewGuid();
        await InsertDocumentAsync(documentId, companyId, kbId, "pdf", Pdf, uploadedBy: userId);

        await factory.ExecuteSqlAsync("delete from auth.users where id = @id", ("id", userId));

        Assert.True(await ScalarAsync<bool>(
            "select created_by is null from public.knowledge_bases where id = @id", ("id", kbId)));
        Assert.True(await ScalarAsync<bool>(
            "select uploaded_by is null from public.knowledge_documents where id = @id", ("id", documentId)));
    }

    [Fact]
    public async Task Created_by_and_uploaded_by_must_be_real_auth_users()
    {
        var (_, companyId, kbId) = await CreateCompanyWithKnowledgeBaseAsync();

        var kbEx = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertKnowledgeBaseAsync(companyId, "Ghost KB", createdBy: Guid.NewGuid()));
        Assert.Equal("fk_knowledge_bases_auth_users_created_by", kbEx.ConstraintName);

        var docEx = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertDocumentAsync(Guid.NewGuid(), companyId, kbId, "pdf", Pdf, uploadedBy: Guid.NewGuid()));
        Assert.Equal("fk_knowledge_documents_auth_users_uploaded_by", docEx.ConstraintName);
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>Ny användare (via API:t) som äger ett nytt företag med en kunskapsbas.</summary>
    private async Task<(Guid UserId, Guid CompanyId, Guid KnowledgeBaseId)> CreateCompanyWithKnowledgeBaseAsync()
    {
        var (userId, client) = await factory.CreateUserClientAsync();
        var company = await CreateCompanyAsync(client, "Knowledge AB");
        var kbId = await InsertKnowledgeBaseAsync(company.Id, $"KB {Guid.NewGuid():N}", createdBy: userId);
        return (userId, company.Id, kbId);
    }

    private async Task<Guid> InsertKnowledgeBaseAsync(
        Guid companyId, string name, string? description = null, Guid? createdBy = null)
    {
        var id = Guid.NewGuid();
        await factory.ExecuteSqlAsync("""
            insert into public.knowledge_bases (id, company_id, name, description, created_by)
            values (@id, @c, @name, @description, @createdBy)
            """,
            ("id", id), ("c", companyId), ("name", name),
            ("description", (object?)description ?? DBNull.Value),
            ("createdBy", (object?)createdBy ?? DBNull.Value));
        return id;
    }

    private Task InsertDocumentAsync(
        Guid id, Guid companyId, Guid kbId, string fileType, string contentType,
        string? storagePath = null, long size = 1234, string? fileName = null, Guid? uploadedBy = null) =>
        factory.ExecuteSqlAsync("""
            insert into public.knowledge_documents
                (id, company_id, knowledge_base_id, file_name, file_type, content_type, size_bytes, storage_path, uploaded_by)
            values (@id, @c, @kb, @fileName, @fileType, @contentType, @size, @path, @uploadedBy)
            """,
            ("id", id), ("c", companyId), ("kb", kbId),
            ("fileName", fileName ?? $"document.{fileType}"),
            ("fileType", fileType), ("contentType", contentType), ("size", size),
            ("path", storagePath ?? KnowledgeDocument.BuildStoragePath(companyId, kbId, id)),
            ("uploadedBy", (object?)uploadedBy ?? DBNull.Value));

    private async Task<T> ScalarAsync<T>(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(factory.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        return (T)(await command.ExecuteScalarAsync())!;
    }
}
