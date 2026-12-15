using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodiaApi.Controllers;
using NodiaApi.Data;
using NodiaApi.Tests.Infrastructure;
using static NodiaApi.Tests.CompaniesTests;
using static NodiaApi.Tests.KnowledgeBasesTests;

namespace NodiaApi.Tests;

/// <summary>
/// Dataisolering för kunskapsbaser: en användare får aldrig se, skapa i eller upptäcka
/// kunskapsbaser i ett företag hen inte är medlem i – oavsett vilka id:n klienten skickar.
/// </summary>
[Collection(ApiCollection.Name)]
public class KnowledgeBaseIsolationTests(NodiaApiFactory factory)
{
    [Fact]
    public async Task Non_member_cannot_list_get_or_create_in_the_company()
    {
        var (_, alice) = await factory.CreateUserClientAsync();
        var (_, bob) = await factory.CreateUserClientAsync();
        var company = await CreateCompanyAsync(alice, "Alice AB");
        var kb = await CreateKnowledgeBaseAsync(alice, company.Id, "Alice Secret KB", "Top secret");

        var list = await bob.GetAsync(BasePath(company.Id));
        var get = await bob.GetAsync($"{BasePath(company.Id)}/{kb.Id}");
        var create = await bob.PostAsJsonAsync(BasePath(company.Id), new { name = "Bob was here" });

        Assert.Equal(HttpStatusCode.NotFound, list.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, create.StatusCode);
        foreach (var response in new[] { list, get, create })
            Assert.DoesNotContain("Alice Secret KB", await response.Content.ReadAsStringAsync());

        var aliceList = await alice.GetFromJsonAsync<List<KnowledgeBaseResponse>>(BasePath(company.Id), NodiaApiFactory.Json);
        Assert.Equal([kb.Id], aliceList!.Select(k => k.Id));
    }

    [Fact]
    public async Task Knowledge_base_from_another_company_is_not_reachable_through_own_company()
    {
        var (_, alice) = await factory.CreateUserClientAsync();
        var (_, bob) = await factory.CreateUserClientAsync();
        var aliceCompany = await CreateCompanyAsync(alice, "Alice AB");
        var bobCompany = await CreateCompanyAsync(bob, "Bob AB");
        var aliceKb = await CreateKnowledgeBaseAsync(alice, aliceCompany.Id, "Alice KB");

        // Bob är medlem i SITT företag (filtret släpper igenom) men frågar efter Alices kunskapsbas.
        var response = await bob.GetAsync($"{BasePath(bobCompany.Id)}/{aliceKb.Id}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Member_of_two_companies_sees_each_companys_knowledge_bases_separately()
    {
        var (_, client) = await factory.CreateUserClientAsync();
        var first = await CreateCompanyAsync(client, "First AB");
        var second = await CreateCompanyAsync(client, "Second AB");
        var firstKb = await CreateKnowledgeBaseAsync(client, first.Id, "First KB");
        var secondKb = await CreateKnowledgeBaseAsync(client, second.Id, "Second KB");

        var firstList = await client.GetFromJsonAsync<List<KnowledgeBaseResponse>>(BasePath(first.Id), NodiaApiFactory.Json);
        var secondList = await client.GetFromJsonAsync<List<KnowledgeBaseResponse>>(BasePath(second.Id), NodiaApiFactory.Json);
        var crossGet = await client.GetAsync($"{BasePath(first.Id)}/{secondKb.Id}");

        Assert.Equal([firstKb.Id], firstList!.Select(kb => kb.Id));
        Assert.Equal([secondKb.Id], secondList!.Select(kb => kb.Id));
        Assert.Equal(HttpStatusCode.NotFound, crossGet.StatusCode);
    }

    [Fact]
    public async Task Document_count_only_counts_the_knowledge_bases_own_documents()
    {
        var (_, client) = await factory.CreateUserClientAsync();
        var first = await CreateCompanyAsync(client, "First AB");
        var second = await CreateCompanyAsync(client, "Second AB");
        var firstKb = await CreateKnowledgeBaseAsync(client, first.Id, "KB");
        var secondKb = await CreateKnowledgeBaseAsync(client, second.Id, "KB");
        await InsertDocumentAsync(factory, second.Id, secondKb.Id);
        await InsertDocumentAsync(factory, second.Id, secondKb.Id);

        var fetched = await client.GetFromJsonAsync<KnowledgeBaseResponse>(
            $"{BasePath(first.Id)}/{firstKb.Id}", NodiaApiFactory.Json);

        Assert.Equal(0, fetched!.DocumentCount);
    }

    [Fact]
    public async Task Removed_member_loses_access_immediately()
    {
        var (_, owner) = await factory.CreateUserClientAsync();
        var (memberId, member) = await factory.CreateUserClientAsync();
        var company = await CreateCompanyAsync(owner, "Shared AB");
        await AddMemberAsync(factory, company.Id, memberId);
        var kb = await CreateKnowledgeBaseAsync(owner, company.Id, "Shared KB");
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync($"{BasePath(company.Id)}/{kb.Id}")).StatusCode);

        await factory.ExecuteSqlAsync(
            "delete from public.company_memberships where company_id = @c and user_id = @u",
            ("c", company.Id), ("u", memberId));

        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"{BasePath(company.Id)}/{kb.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync(BasePath(company.Id))).StatusCode);
    }

    [Fact]
    public async Task Foreign_and_nonexistent_knowledge_base_give_identical_responses()
    {
        var (_, alice) = await factory.CreateUserClientAsync();
        var (_, bob) = await factory.CreateUserClientAsync();
        var aliceCompany = await CreateCompanyAsync(alice, "Alice AB");
        var bobCompany = await CreateCompanyAsync(bob, "Bob AB");
        var aliceKb = await CreateKnowledgeBaseAsync(alice, aliceCompany.Id, "Alice KB");

        var foreign = await bob.GetAsync($"{BasePath(bobCompany.Id)}/{aliceKb.Id}");
        var nonexistent = await bob.GetAsync($"{BasePath(bobCompany.Id)}/{Guid.NewGuid()}");

        Assert.Equal(nonexistent.StatusCode, foreign.StatusCode);
        Assert.Equal(await ProblemShapeAsync(nonexistent), await ProblemShapeAsync(foreign));
    }

    [Theory]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("not-a-guid")]
    [InlineData("1")]
    [InlineData("%27%20or%201%3D1--")] // ' or 1=1--
    public async Task Manipulated_knowledge_base_id_gives_not_found(string knowledgeBaseId)
    {
        var (_, client) = await factory.CreateUserClientAsync();
        var company = await CreateCompanyAsync(client, "Own AB");
        await CreateKnowledgeBaseAsync(client, company.Id, "Own KB");

        var response = await client.GetAsync($"{BasePath(company.Id)}/{knowledgeBaseId}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Client_supplied_company_creator_id_and_count_are_ignored()
    {
        var (aliceId, alice) = await factory.CreateUserClientAsync();
        var (bobId, bob) = await factory.CreateUserClientAsync();
        var aliceCompany = await CreateCompanyAsync(alice, "Alice AB");
        var bobCompany = await CreateCompanyAsync(bob, "Bob AB");
        var spoofedId = Guid.NewGuid();

        // Alice försöker lägga kunskapsbasen i Bobs företag via body, query och header.
        var request = new HttpRequestMessage(HttpMethod.Post, $"{BasePath(aliceCompany.Id)}?companyId={bobCompany.Id}")
        {
            Content = JsonContent.Create(new
            {
                name = "Spoofed KB",
                id = spoofedId,
                companyId = bobCompany.Id,
                company_id = bobCompany.Id,
                createdBy = bobId,
                documentCount = 99,
            }),
        };
        request.Headers.Add("X-Company-Id", bobCompany.Id.ToString());
        var response = await alice.SendAsync(request);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<KnowledgeBaseResponse>(NodiaApiFactory.Json);
        Assert.NotEqual(spoofedId, body!.Id);
        Assert.Equal(0, body.DocumentCount);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var stored = await db.KnowledgeBases.SingleAsync(kb => kb.Id == body.Id);
        Assert.Equal(aliceCompany.Id, stored.CompanyId);
        Assert.Equal(aliceId, stored.CreatedBy);
        Assert.False(await db.KnowledgeBases.AnyAsync(kb => kb.CompanyId == bobCompany.Id));
    }

    private static async Task<string> ProblemShapeAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        return $"{root.GetProperty("type")}|{root.GetProperty("title")}|{root.GetProperty("status")}";
    }
}
