using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodiaApi.Controllers;
using NodiaApi.Data;
using NodiaApi.Models;
using NodiaApi.Tests.Infrastructure;
using static NodiaApi.Tests.CompaniesTests;

namespace NodiaApi.Tests;

/// <summary>Skapa, lista och hämta kunskapsbaser i ett företag där användaren är medlem.</summary>
[Collection(ApiCollection.Name)]
public class KnowledgeBasesTests(NodiaApiFactory factory)
{
    [Fact]
    public async Task Create_returns_201_with_location_and_trimmed_values()
    {
        var (userId, client) = await factory.CreateUserClientAsync();
        var company = await CreateCompanyAsync(client, "Acme AB");

        var response = await client.PostAsJsonAsync(BasePath(company.Id),
            new { name = "  Policies  ", description = "  Internal policies.  " });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<KnowledgeBaseResponse>(NodiaApiFactory.Json);
        Assert.NotNull(body);
        Assert.Equal("Policies", body.Name);
        Assert.Equal("Internal policies.", body.Description);
        Assert.Equal(0, body.DocumentCount);
        Assert.Equal($"{BasePath(company.Id)}/{body.Id}", response.Headers.Location?.AbsolutePath);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var stored = await db.KnowledgeBases.SingleAsync(kb => kb.Id == body.Id);
        Assert.Equal(company.Id, stored.CompanyId);
        Assert.Equal(userId, stored.CreatedBy);
        Assert.Equal(body.CreatedAt, stored.CreatedAt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Create_stores_missing_or_blank_description_as_null(string? description)
    {
        var (_, client) = await factory.CreateUserClientAsync();
        var company = await CreateCompanyAsync(client, "Acme AB");

        var created = await CreateKnowledgeBaseAsync(client, company.Id, "Handbook", description);

        Assert.Null(created.Description);
    }

    [Fact]
    public async Task A_plain_member_can_create_list_and_get()
    {
        var (_, owner) = await factory.CreateUserClientAsync();
        var (memberId, member) = await factory.CreateUserClientAsync();
        var company = await CreateCompanyAsync(owner, "Shared AB");
        await AddMemberAsync(factory, company.Id, memberId);

        var created = await CreateKnowledgeBaseAsync(member, company.Id, "Member KB");
        var list = await member.GetFromJsonAsync<List<KnowledgeBaseResponse>>(BasePath(company.Id), NodiaApiFactory.Json);
        var fetched = await member.GetFromJsonAsync<KnowledgeBaseResponse>(
            $"{BasePath(company.Id)}/{created.Id}", NodiaApiFactory.Json);

        Assert.Equal([created.Id], list!.Select(kb => kb.Id));
        Assert.Equal(created, fetched);
    }

    [Fact]
    public async Task List_returns_the_companys_knowledge_bases_sorted_by_name_with_document_count()
    {
        var (_, client) = await factory.CreateUserClientAsync();
        var company = await CreateCompanyAsync(client, "Acme AB");
        var zeta = await CreateKnowledgeBaseAsync(client, company.Id, "Zeta");
        var alpha = await CreateKnowledgeBaseAsync(client, company.Id, "Alpha", "First");
        await InsertDocumentAsync(factory, company.Id, alpha.Id);
        await InsertDocumentAsync(factory, company.Id, alpha.Id);
        await InsertDocumentAsync(factory, company.Id, zeta.Id);

        var list = (await client.GetFromJsonAsync<List<KnowledgeBaseResponse>>(BasePath(company.Id), NodiaApiFactory.Json))!;

        Assert.Equal(["Alpha", "Zeta"], list.Select(kb => kb.Name));
        Assert.Equal([2, 1], list.Select(kb => kb.DocumentCount));
        Assert.Equal("First", list[0].Description);
    }

    [Fact]
    public async Task List_is_empty_for_a_new_company()
    {
        var (_, client) = await factory.CreateUserClientAsync();
        var company = await CreateCompanyAsync(client, "Empty AB");

        var list = await client.GetFromJsonAsync<List<KnowledgeBaseResponse>>(BasePath(company.Id), NodiaApiFactory.Json);

        Assert.Empty(list!);
    }

    [Fact]
    public async Task Get_returns_the_knowledge_base_with_document_count()
    {
        var (_, client) = await factory.CreateUserClientAsync();
        var company = await CreateCompanyAsync(client, "Acme AB");
        var created = await CreateKnowledgeBaseAsync(client, company.Id, "Contracts", "All contracts");
        await InsertDocumentAsync(factory, company.Id, created.Id);

        var fetched = await client.GetFromJsonAsync<KnowledgeBaseResponse>(
            $"{BasePath(company.Id)}/{created.Id}", NodiaApiFactory.Json);

        Assert.Equal(created with { DocumentCount = 1 }, fetched);
    }

    [Fact]
    public async Task Get_unknown_knowledge_base_gives_not_found()
    {
        var (_, client) = await factory.CreateUserClientAsync();
        var company = await CreateCompanyAsync(client, "Acme AB");

        var response = await client.GetAsync($"{BasePath(company.Id)}/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("Policies")]
    [InlineData("policies")]
    [InlineData("  POLICIES  ")]
    public async Task Duplicate_name_in_the_same_company_gives_409(string duplicate)
    {
        var (_, client) = await factory.CreateUserClientAsync();
        var company = await CreateCompanyAsync(client, "Acme AB");
        await CreateKnowledgeBaseAsync(client, company.Id, "Policies");

        var response = await client.PostAsJsonAsync(BasePath(company.Id), new { name = duplicate });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("application/problem+json", response.Content.Headers.ContentType?.ToString());
        var list = await client.GetFromJsonAsync<List<KnowledgeBaseResponse>>(BasePath(company.Id), NodiaApiFactory.Json);
        Assert.Single(list!);
    }

    [Fact]
    public async Task The_same_name_is_allowed_in_different_companies()
    {
        var (_, client) = await factory.CreateUserClientAsync();
        var first = await CreateCompanyAsync(client, "First AB");
        var second = await CreateCompanyAsync(client, "Second AB");

        await CreateKnowledgeBaseAsync(client, first.Id, "Policies");
        var response = await client.PostAsJsonAsync(BasePath(second.Id), new { name = "Policies" });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    public static TheoryData<object> InvalidBodies => new()
    {
        new { name = (string?)null },
        new { name = "" },
        new { name = "   " },
        new { name = new string('x', 101) },
        new { name = "Valid", description = new string('x', 1001) },
        new { name = 123 },
        new { description = "Only a description" },
    };

    [Theory]
    [MemberData(nameof(InvalidBodies))]
    public async Task Create_rejects_invalid_input(object body)
    {
        var (_, client) = await factory.CreateUserClientAsync();
        var company = await CreateCompanyAsync(client, "Acme AB");

        var response = await client.PostAsJsonAsync(BasePath(company.Id), body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var list = await client.GetFromJsonAsync<List<KnowledgeBaseResponse>>(BasePath(company.Id), NodiaApiFactory.Json);
        Assert.Empty(list!);
    }

    [Fact]
    public async Task Create_rejects_missing_body()
    {
        var (_, client) = await factory.CreateUserClientAsync();
        var company = await CreateCompanyAsync(client, "Acme AB");

        var response = await client.PostAsync(BasePath(company.Id),
            new StringContent("", System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Create_accepts_maximum_name_and_description_length()
    {
        var (_, client) = await factory.CreateUserClientAsync();
        var company = await CreateCompanyAsync(client, "Acme AB");

        var created = await CreateKnowledgeBaseAsync(client, company.Id,
            new string('n', KnowledgeBase.NameMaxLength), new string('d', KnowledgeBase.DescriptionMaxLength));

        Assert.Equal(KnowledgeBase.NameMaxLength, created.Name.Length);
        Assert.Equal(KnowledgeBase.DescriptionMaxLength, created.Description!.Length);
    }

    // ---------------------------------------------------------------- helpers

    internal static string BasePath(Guid companyId) => $"/api/companies/{companyId}/knowledge-bases";

    internal static async Task<KnowledgeBaseResponse> CreateKnowledgeBaseAsync(
        HttpClient client, Guid companyId, string name, string? description = null)
    {
        var response = await client.PostAsJsonAsync(BasePath(companyId), new { name, description });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<KnowledgeBaseResponse>(NodiaApiFactory.Json))!;
    }

    /// <summary>Det finns ännu ingen inbjudnings-endpoint – medlemskapet läggs in direkt i databasen.</summary>
    internal static Task AddMemberAsync(NodiaApiFactory factory, Guid companyId, Guid userId) =>
        factory.ExecuteSqlAsync(
            "insert into public.company_memberships (company_id, user_id, role) values (@c, @u, 'member')",
            ("c", companyId), ("u", userId));

    /// <summary>Dokument-endpoints finns inte än (steg 4) – raden läggs in direkt i databasen.</summary>
    internal static Task InsertDocumentAsync(NodiaApiFactory factory, Guid companyId, Guid knowledgeBaseId)
    {
        var id = Guid.NewGuid();
        return factory.ExecuteSqlAsync("""
            insert into public.knowledge_documents
                (id, company_id, knowledge_base_id, file_name, file_type, content_type, size_bytes, storage_path)
            values (@id, @c, @kb, 'doc.pdf', 'pdf', 'application/pdf', 1234, @path)
            """,
            ("id", id), ("c", companyId), ("kb", knowledgeBaseId),
            ("path", KnowledgeDocument.BuildStoragePath(companyId, knowledgeBaseId, id)));
    }
}
