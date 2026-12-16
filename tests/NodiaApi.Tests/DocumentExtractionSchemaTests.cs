using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NodiaApi.Data;
using NodiaApi.Extraction;
using NodiaApi.Models;
using NodiaApi.Tests.Infrastructure;
using static NodiaApi.Tests.CompaniesTests;

namespace NodiaApi.Tests;

/// <summary>
/// Databasens egna skydd för document_extractions – körs mot testdatabasen efter den RIKTIGA
/// migrationen och gäller därför oavsett vad API:t gör (försvar på djupet). Dessutom att EF
/// sparar och läser jsonb, enums och concurrency-token rätt.
/// Leverantörer och produkter är påhittade.
/// </summary>
[Collection(ApiCollection.Name)]
public class DocumentExtractionSchemaTests(NodiaApiFactory factory)
{
    private const string ProductJson =
        """{"supplierName":"Fjällbo Verktyg AB","productName":"Skruvdragare FX-200","articleNumber":"FX-200-SE","description":null}""";

    private static readonly HashSet<string> JsonColumns = ["ai_result", "ai_issues", "reviewed_data"];

    // ================================================================== giltiga rader

    [Theory]
    [InlineData("processing")]
    [InlineData("needs_review")]
    [InlineData("approved")]
    [InlineData("failed")]
    public async Task A_valid_extraction_can_be_stored_in_every_status(string status)
    {
        var doc = await CreateDocumentAsync();

        var id = await InsertExtractionAsync(doc, status);

        Assert.Equal(status, await ScalarAsync<string>(
            "select status from public.document_extractions where id = @id", ("id", id)));
    }

    [Fact]
    public async Task A_document_can_have_a_history_of_extractions()
    {
        var doc = await CreateDocumentAsync();

        await InsertExtractionAsync(doc, "failed");
        await InsertExtractionAsync(doc, "failed");
        await InsertExtractionAsync(doc, "needs_review");
        await InsertExtractionAsync(doc, "needs_review");
        await InsertExtractionAsync(doc, "approved");
        await InsertExtractionAsync(doc, "processing");

        Assert.Equal(6, await ScalarAsync<long>(
            "select count(*) from public.document_extractions where document_id = @d", ("d", doc.DocumentId)));
    }

    // ================================================================== isolering

    [Fact]
    public async Task Extraction_cannot_point_to_a_document_in_another_company()
    {
        var alice = await CreateDocumentAsync();
        var bob = await CreateDocumentAsync();

        // Bobs företag och kunskapsbas + Alices dokument: den sammansatta FK:n måste stoppa det.
        var ex = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertExtractionAsync(bob with { DocumentId = alice.DocumentId }, "processing"));

        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, ex.SqlState);
        Assert.Equal("fk_document_extractions_knowledge_documents", ex.ConstraintName);
    }

    [Fact]
    public async Task Extraction_cannot_point_to_a_document_in_another_knowledge_base_of_the_same_company()
    {
        var doc = await CreateDocumentAsync();
        var otherKbId = await InsertKnowledgeBaseAsync(doc.CompanyId);

        var ex = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertExtractionAsync(doc with { KnowledgeBaseId = otherKbId }, "processing"));

        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, ex.SqlState);
        Assert.Equal("fk_document_extractions_knowledge_documents", ex.ConstraintName);
    }

    [Fact]
    public async Task Extraction_cannot_be_moved_to_another_company()
    {
        var doc = await CreateDocumentAsync();
        var other = await CreateDocumentAsync();
        var id = await InsertExtractionAsync(doc, "needs_review");

        var ex = await Assert.ThrowsAsync<PostgresException>(() => factory.ExecuteSqlAsync(
            "update public.document_extractions set company_id = @c, knowledge_base_id = @kb where id = @id",
            ("c", other.CompanyId), ("kb", other.KnowledgeBaseId), ("id", id)));

        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, ex.SqlState);
    }

    // ================================================================== status och kolumner

    [Theory]
    [InlineData("done")]
    [InlineData("NEEDS_REVIEW")]
    [InlineData("needsreview")]
    [InlineData("")]
    public async Task Unknown_status_is_rejected(string status)
    {
        var doc = await CreateDocumentAsync();

        // Postgres prövar CHECK-reglerna i bokstavsordning. Med completed_at satt bryter raden
        // bara mot status-regeln, så det är den vi ser.
        var ex = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertExtractionAsync(doc, "processing", ("status", status), ("completed_at", DateTimeOffset.UtcNow)));

        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
        Assert.Equal("ck_document_extractions_status", ex.ConstraintName);
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("AI_UNAVAILABLE")]
    [InlineData("Provider returned 500: internal details ...")]
    public async Task Unknown_error_code_is_rejected(string errorCode)
    {
        var doc = await CreateDocumentAsync();

        var ex = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertExtractionAsync(doc, "failed", ("error_code", errorCode)));

        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
        Assert.Equal("ck_document_extractions_error_code", ex.ConstraintName);
    }

    /// <summary>
    /// Varje rad utgår från en giltig rad i <c>status</c> och ändrar det som ska bryta EN regel.
    /// Kolumnvärdena skrivs som SQL-text: "null", "now", "json:..." eller ett vanligt värde.
    /// </summary>
    public static TheoryData<string, string[], string> InconsistentRows => new()
    {
        // Felkod om och endast om misslyckad
        { "failed", ["error_code=null"], "ck_document_extractions_error_code_iff_failed" },
        { "needs_review", ["error_code=ai_refused"], "ck_document_extractions_error_code_iff_failed" },
        // Klar-tid om och endast om klar
        { "processing", ["completed_at=now"], "ck_document_extractions_completed_at_iff_done" },
        { "needs_review", ["completed_at=null"], "ck_document_extractions_completed_at_iff_done" },
        { "failed", ["completed_at=null"], "ck_document_extractions_completed_at_iff_done" },
        // AI-resultat om och endast om lyckad
        { "needs_review", ["ai_result=null", "ai_issues=null"], "ck_document_extractions_ai_result_iff_succeeded" },
        { "failed", [$"ai_result=json:{ProductJson}", "ai_issues=json:[]"], "ck_document_extractions_ai_result_iff_succeeded" },
        { "processing", [$"ai_result=json:{ProductJson}", "ai_issues=json:[]"], "ck_document_extractions_ai_result_iff_succeeded" },
        { "needs_review", ["ai_issues=null"], "ck_document_extractions_ai_issues_with_ai_result" },
        // Granskad data
        { "needs_review", [$"reviewed_data=json:{ProductJson}"], "ck_document_extractions_reviewed_data_with_reviewed_at" },
        { "needs_review", ["reviewed_at=now"], "ck_document_extractions_reviewed_data_with_reviewed_at" },
        { "failed", [$"reviewed_data=json:{ProductJson}", "reviewed_at=now"], "ck_document_extractions_reviewed_data_only_when_succeeded" },
        // Godkännande
        { "approved", ["approved_at=null"], "ck_document_extractions_approved_at_iff_approved" },
        { "needs_review", ["approved_at=now"], "ck_document_extractions_approved_at_iff_approved" },
        { "approved", ["reviewed_data=null", "reviewed_at=null"], "ck_document_extractions_approved_requires_reviewed_data" },
        // JSON-form
        { "needs_review", ["ai_result=json:[]"], "ck_document_extractions_json_types" },
        { "needs_review", ["ai_result=json:\"text\""], "ck_document_extractions_json_types" },
        { "needs_review", ["ai_issues=json:{}"], "ck_document_extractions_json_types" },
        { "approved", ["reviewed_data=json:null"], "ck_document_extractions_json_types" },
        // Övrigt
        { "processing", ["schema_version=0"], "ck_document_extractions_schema_version_positive" },
        { "needs_review", ["output_tokens=-1"], "ck_document_extractions_counts_not_negative" },
        { "needs_review", ["page_count=-5"], "ck_document_extractions_counts_not_negative" },
        { "needs_review", ["ai_model=null"], "ck_document_extractions_ai_provider_and_model" },
        { "needs_review", ["ai_provider=   "], "ck_document_extractions_ai_provider_and_model" },
    };

    [Theory]
    [MemberData(nameof(InconsistentRows))]
    public async Task Status_and_columns_must_be_consistent(string status, string[] changes, string constraint)
    {
        var doc = await CreateDocumentAsync();
        var overrides = changes.Select(ParseChange).ToArray();

        var ex = await Assert.ThrowsAsync<PostgresException>(() => InsertExtractionAsync(doc, status, overrides));

        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
        Assert.Equal(constraint, ex.ConstraintName);
    }

    // ================================================================== en åt gången

    [Fact]
    public async Task Only_one_extraction_per_document_can_be_processing()
    {
        var doc = await CreateDocumentAsync();
        var other = await CreateDocumentAsync();
        await InsertExtractionAsync(doc, "processing");

        var ex = await Assert.ThrowsAsync<PostgresException>(() => InsertExtractionAsync(doc, "processing"));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, ex.SqlState);
        Assert.Equal("ux_document_extractions_document_id_processing", ex.ConstraintName);

        // Ett annat dokument får köra samtidigt.
        await InsertExtractionAsync(other, "processing");
    }

    [Fact]
    public async Task Only_one_extraction_per_document_can_be_approved()
    {
        var doc = await CreateDocumentAsync();
        await InsertExtractionAsync(doc, "approved");
        var second = await InsertExtractionAsync(doc, "needs_review");

        // Att godkänna en andra extraktion av samma dokument stoppas.
        var ex = await Assert.ThrowsAsync<PostgresException>(() => factory.ExecuteSqlAsync("""
            update public.document_extractions
            set status = 'approved', reviewed_data = ai_result, reviewed_at = now(), approved_at = now()
            where id = @id
            """, ("id", second)));

        Assert.Equal(PostgresErrorCodes.UniqueViolation, ex.SqlState);
        Assert.Equal("ux_document_extractions_document_id_approved", ex.ConstraintName);
    }

    // ================================================================== radering

    [Fact]
    public async Task Deleting_a_document_removes_its_extractions()
    {
        var doc = await CreateDocumentAsync();
        await InsertExtractionAsync(doc, "approved");

        await factory.ExecuteSqlAsync("delete from public.knowledge_documents where id = @id", ("id", doc.DocumentId));

        Assert.Equal(0, await CountExtractionsAsync("document_id", doc.DocumentId));
    }

    [Fact]
    public async Task Deleting_a_company_removes_its_extractions()
    {
        var doc = await CreateDocumentAsync();
        await InsertExtractionAsync(doc, "needs_review");

        await factory.ExecuteSqlAsync("delete from public.companies where id = @id", ("id", doc.CompanyId));

        Assert.Equal(0, await CountExtractionsAsync("company_id", doc.CompanyId));
    }

    [Fact]
    public async Task Deleting_an_auth_user_keeps_approved_extractions_but_clears_who()
    {
        // Viktigt: CHECK-reglerna får inte kräva approved_by – då skulle "on delete set null"
        // misslyckas och användaren gå inte att radera.
        var doc = await CreateDocumentAsync();
        var id = await InsertExtractionAsync(doc, "approved",
            ("created_by", doc.UserId), ("reviewed_by", doc.UserId), ("approved_by", doc.UserId));

        await factory.ExecuteSqlAsync("delete from auth.users where id = @id", ("id", doc.UserId));

        Assert.True(await ScalarAsync<bool>("""
            select status = 'approved' and created_by is null and reviewed_by is null and approved_by is null
            from public.document_extractions where id = @id
            """, ("id", id)));
    }

    [Theory]
    [InlineData("created_by", "fk_document_extractions_auth_users_created_by")]
    [InlineData("reviewed_by", "fk_document_extractions_auth_users_reviewed_by")]
    [InlineData("approved_by", "fk_document_extractions_auth_users_approved_by")]
    public async Task Users_must_be_real_auth_users(string column, string constraint)
    {
        var doc = await CreateDocumentAsync();

        var ex = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertExtractionAsync(doc, "approved", (column, Guid.NewGuid())));

        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, ex.SqlState);
        Assert.Equal(constraint, ex.ConstraintName);
    }

    // ================================================================== EF: C# <-> databas

    [Fact]
    public async Task Ef_saves_and_reads_back_json_enums_and_metadata()
    {
        var doc = await CreateDocumentAsync();
        var aiResult = new ProductData("Fjällbo Verktyg AB", "Skruvdragare FX-200", null, "Rad ett\nRad två");
        ProductFieldIssue[] issues = [new(ProductFields.ProductName, ProductIssueCode.NotFoundInSource)];
        var reviewed = aiResult with { ArticleNumber = "FX-200-SE" };

        var id = await SaveAsync(new DocumentExtraction
        {
            CompanyId = doc.CompanyId,
            KnowledgeBaseId = doc.KnowledgeBaseId,
            DocumentId = doc.DocumentId,
            Status = ExtractionStatus.NeedsReview,
            AiResult = aiResult,
            AiIssues = issues,
            ReviewedData = reviewed,
            ReviewedAt = DateTimeOffset.UtcNow,
            ReviewedBy = doc.UserId,
            SchemaVersion = ProductDataLimits.SchemaVersion,
            AiProvider = "gemini",
            AiModel = "gemini-test-model",
            PromptVersion = 1,
            PageCount = 2,
            TextCharCount = 1234,
            InputTokens = 900,
            OutputTokens = 80,
            CreatedBy = doc.UserId,
            CompletedAt = DateTimeOffset.UtcNow,
        });

        await using (var db = CreateDbContext())
        {
            var loaded = await db.DocumentExtractions.SingleAsync(x => x.Id == id);
            Assert.Equal(ExtractionStatus.NeedsReview, loaded.Status);
            Assert.Null(loaded.ErrorCode);
            Assert.Equal(aiResult, loaded.AiResult);
            Assert.Equal(issues, loaded.AiIssues);
            Assert.Equal(reviewed, loaded.ReviewedData);
            Assert.Equal("gemini-test-model", loaded.AiModel);
            Assert.NotEqual(0u, loaded.Version);
        }

        // I databasen: snake_case-status, camelCase-JSON med samma namn som ProductFields,
        // enums som text och ingen beräknad "blocksApproval".
        Assert.Equal("needs_review", await ScalarAsync<string>(
            "select status from public.document_extractions where id = @id", ("id", id)));
        Assert.Equal("FX-200-SE", await ScalarAsync<string>(
            $"select reviewed_data ->> '{ProductFields.ArticleNumber}' from public.document_extractions where id = @id", ("id", id)));
        Assert.True(await ScalarAsync<bool>(
            $"select ai_result ? '{ProductFields.ArticleNumber}' and ai_result -> '{ProductFields.ArticleNumber}' = 'null'::jsonb from public.document_extractions where id = @id",
            ("id", id)));
        Assert.Equal("""[{"code": "notFoundInSource", "field": "productName"}]""", await ScalarAsync<string>(
            "select ai_issues::text from public.document_extractions where id = @id", ("id", id)));
    }

    [Fact]
    public async Task Every_error_code_in_code_is_allowed_by_the_database()
    {
        // Skyddar mot att någon lägger till ett enum-värde men glömmer migrationen.
        var doc = await CreateDocumentAsync();

        foreach (var code in Enum.GetValues<ExtractionErrorCode>())
        {
            var id = await SaveAsync(NewExtraction(doc, ExtractionStatus.Failed, e =>
            {
                e.ErrorCode = code;
                e.CompletedAt = DateTimeOffset.UtcNow;
            }));

            await using var db = CreateDbContext();
            Assert.Equal(code, (await db.DocumentExtractions.SingleAsync(x => x.Id == id)).ErrorCode);
        }
    }

    [Fact]
    public async Task Every_status_in_code_is_allowed_by_the_database()
    {
        foreach (var status in Enum.GetValues<ExtractionStatus>())
        {
            var doc = await CreateDocumentAsync();
            await InsertExtractionAsync(doc, AppDbContext.ToDatabaseValue(status));

            await using var db = CreateDbContext();
            Assert.Equal(status, (await db.DocumentExtractions.SingleAsync(x => x.DocumentId == doc.DocumentId)).Status);
        }
    }

    [Fact]
    public async Task Changing_reviewed_data_is_saved()
    {
        var doc = await CreateDocumentAsync();
        var id = await InsertExtractionAsync(doc, "needs_review");

        await using (var db = CreateDbContext())
        {
            var extraction = await db.DocumentExtractions.SingleAsync(x => x.Id == id);
            extraction.ReviewedData = extraction.AiResult! with { ProductName = "Skruvdragare FX-200 Pro" };
            extraction.ReviewedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
        }

        await using (var db = CreateDbContext())
        {
            var extraction = await db.DocumentExtractions.SingleAsync(x => x.Id == id);
            Assert.Equal("Skruvdragare FX-200 Pro", extraction.ReviewedData!.ProductName);
        }
    }

    [Fact]
    public async Task Concurrent_reviews_cannot_silently_overwrite_each_other()
    {
        var doc = await CreateDocumentAsync();
        var id = await InsertExtractionAsync(doc, "needs_review");

        // Två granskare läser samma version ...
        await using var first = CreateDbContext();
        await using var second = CreateDbContext();
        var a = await first.DocumentExtractions.SingleAsync(x => x.Id == id);
        var b = await second.DocumentExtractions.SingleAsync(x => x.Id == id);

        // ... den första sparar ...
        a.ReviewedData = a.AiResult! with { ProductName = "Granskare A" };
        a.ReviewedAt = DateTimeOffset.UtcNow;
        await first.SaveChangesAsync();

        // ... och den andra stoppas, i stället för att skriva över A:s ändring.
        b.ReviewedData = b.AiResult! with { ProductName = "Granskare B" };
        b.ReviewedAt = DateTimeOffset.UtcNow;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());

        Assert.Equal("Granskare A", await ScalarAsync<string>(
            "select reviewed_data ->> 'productName' from public.document_extractions where id = @id", ("id", id)));
    }

    // ================================================================== hjälpmetoder

    private sealed record TestDocument(Guid UserId, Guid CompanyId, Guid KnowledgeBaseId, Guid DocumentId);

    /// <summary>Ny användare (via API:t) som äger ett nytt företag med en kunskapsbas och en PDF.</summary>
    private async Task<TestDocument> CreateDocumentAsync()
    {
        var (userId, client) = await factory.CreateUserClientAsync();
        var company = await CreateCompanyAsync(client, "Fjällbo Verktyg AB");
        var kbId = await InsertKnowledgeBaseAsync(company.Id);
        var documentId = Guid.NewGuid();
        await factory.ExecuteSqlAsync("""
            insert into public.knowledge_documents
                (id, company_id, knowledge_base_id, file_name, file_type, content_type, size_bytes, storage_path)
            values (@id, @c, @kb, 'produktblad.pdf', 'pdf', 'application/pdf', 1234, @path)
            """,
            ("id", documentId), ("c", company.Id), ("kb", kbId),
            ("path", KnowledgeDocument.BuildStoragePath(company.Id, kbId, documentId)));
        return new TestDocument(userId, company.Id, kbId, documentId);
    }

    private async Task<Guid> InsertKnowledgeBaseAsync(Guid companyId)
    {
        var id = Guid.NewGuid();
        await factory.ExecuteSqlAsync(
            "insert into public.knowledge_bases (id, company_id, name) values (@id, @c, @name)",
            ("id", id), ("c", companyId), ("name", $"Leverantörsdokument {id:N}"));
        return id;
    }

    /// <summary>En giltig rad i <paramref name="status"/> (snake_case), med valfria ändringar.</summary>
    private async Task<Guid> InsertExtractionAsync(
        TestDocument doc, string status, params (string Column, object? Value)[] overrides)
    {
        var id = Guid.NewGuid();
        var values = new Dictionary<string, object?>
        {
            ["id"] = id,
            ["company_id"] = doc.CompanyId,
            ["knowledge_base_id"] = doc.KnowledgeBaseId,
            ["document_id"] = doc.DocumentId,
            ["status"] = status,
            ["schema_version"] = 1,
        };

        var now = DateTimeOffset.UtcNow;
        switch (status)
        {
            case "needs_review" or "approved":
                values["completed_at"] = now;
                values["ai_result"] = ProductJson;
                values["ai_issues"] = "[]";
                values["ai_provider"] = "gemini";
                values["ai_model"] = "gemini-test-model";
                if (status == "approved")
                {
                    values["reviewed_data"] = ProductJson;
                    values["reviewed_at"] = now;
                    values["approved_at"] = now;
                }
                break;
            case "failed":
                values["completed_at"] = now;
                values["error_code"] = "ai_unavailable";
                break;
        }

        foreach (var (column, value) in overrides)
            values[column] = value;

        var columns = values.Keys.ToList();
        var sql = $"""
            insert into public.document_extractions ({string.Join(", ", columns)})
            values ({string.Join(", ", columns.Select(c => JsonColumns.Contains(c) ? $"@{c}::jsonb" : $"@{c}"))})
            """;
        await factory.ExecuteSqlAsync(sql, columns.Select(c => (c, values[c] ?? DBNull.Value)).ToArray());
        return id;
    }

    /// <summary>"kolumn=värde" -> ändring. "null" = NULL, "now" = nu, "json:..." = JSON-text.</summary>
    private static (string Column, object? Value) ParseChange(string change)
    {
        var separator = change.IndexOf('=');
        var column = change[..separator];
        var value = change[(separator + 1)..];
        return value switch
        {
            "null" => (column, null),
            "now" => (column, DateTimeOffset.UtcNow),
            _ when value.StartsWith("json:", StringComparison.Ordinal) => (column, value["json:".Length..]),
            _ when int.TryParse(value, out var number) => (column, number),
            _ => (column, value),
        };
    }

    private static DocumentExtraction NewExtraction(
        TestDocument doc, ExtractionStatus status, Action<DocumentExtraction> configure)
    {
        var extraction = new DocumentExtraction
        {
            CompanyId = doc.CompanyId,
            KnowledgeBaseId = doc.KnowledgeBaseId,
            DocumentId = doc.DocumentId,
            Status = status,
            SchemaVersion = ProductDataLimits.SchemaVersion,
        };
        configure(extraction);
        return extraction;
    }

    private async Task<Guid> SaveAsync(DocumentExtraction extraction)
    {
        await using var db = CreateDbContext();
        db.DocumentExtractions.Add(extraction);
        await db.SaveChangesAsync();
        return extraction.Id;
    }

    /// <summary>En egen DbContext per anrop – som en egen HTTP-förfrågan i API:t.</summary>
    private AppDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(factory.ConnectionString).Options);

    private Task<long> CountExtractionsAsync(string column, Guid value) =>
        ScalarAsync<long>($"select count(*) from public.document_extractions where {column} = @v", ("v", value));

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
