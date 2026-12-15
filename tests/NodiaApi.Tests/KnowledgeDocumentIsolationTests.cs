using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodiaApi.Controllers;
using NodiaApi.Data;
using NodiaApi.Models;
using NodiaApi.Tests.Infrastructure;
using static NodiaApi.Tests.CompaniesTests;
using static NodiaApi.Tests.KnowledgeBasesTests;
using static NodiaApi.Tests.KnowledgeDocumentsTests;

namespace NodiaApi.Tests;

/// <summary>
/// Dataisolering för dokument: företag, kunskapsbas och dokument måste alltid höra ihop,
/// och ingen kan nå ett annat företags filer – oavsett vilka id:n som skickas.
/// </summary>
[Collection(ApiCollection.Name)]
public class KnowledgeDocumentIsolationTests(NodiaApiFactory factory)
{
    [Fact]
    public async Task Non_member_cannot_list_upload_download_or_delete()
    {
        var alice = await CreateOwnerWithDocumentAsync("Alice");
        var (_, bob) = await factory.CreateUserClientAsync();
        var path = DocumentsPath(alice.CompanyId, alice.KnowledgeBaseId);

        var list = await bob.GetAsync(path);
        var upload = await bob.PostAsync(path, FileForm(TestDocuments.Pdf(), "bob.pdf"));
        var download = await bob.GetAsync($"{path}/{alice.DocumentId}/content");
        var delete = await bob.DeleteAsync($"{path}/{alice.DocumentId}");

        foreach (var response in new[] { list, upload, download, delete })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.DoesNotContain("Alice", await response.Content.ReadAsStringAsync());
        }

        // Inget har ändrats: Alices dokument finns kvar och inget nytt har lagts till.
        var aliceList = await alice.Client.GetFromJsonAsync<List<DocumentResponse>>(path, NodiaApiFactory.Json);
        Assert.Equal([alice.DocumentId], aliceList!.Select(d => d.Id));
        Assert.Single(factory.Storage.PathsStartingWith($"{alice.CompanyId}/"));
    }

    [Fact]
    public async Task Document_from_another_company_is_not_reachable_through_own_company()
    {
        var alice = await CreateOwnerWithDocumentAsync("Alice");
        var bob = await CreateOwnerWithDocumentAsync("Bob");

        // Bob använder SITT företag (filtret släpper igenom) men Alices kunskapsbas och dokument.
        var viaOwnCompany = DocumentsPath(bob.CompanyId, alice.KnowledgeBaseId);
        // ...och sin egen kunskapsbas med Alices dokument-id.
        var viaOwnKb = DocumentsPath(bob.CompanyId, bob.KnowledgeBaseId);

        var responses = new[]
        {
            await bob.Client.GetAsync(viaOwnCompany),
            await bob.Client.PostAsync(viaOwnCompany, FileForm(TestDocuments.Pdf(), "x.pdf")),
            await bob.Client.GetAsync($"{viaOwnCompany}/{alice.DocumentId}/content"),
            await bob.Client.DeleteAsync($"{viaOwnCompany}/{alice.DocumentId}"),
            await bob.Client.GetAsync($"{viaOwnKb}/{alice.DocumentId}/content"),
            await bob.Client.DeleteAsync($"{viaOwnKb}/{alice.DocumentId}"),
        };

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));
        Assert.True(factory.Storage.Contains(KnowledgeDocument.BuildStoragePath(alice.CompanyId, alice.KnowledgeBaseId, alice.DocumentId)));
        Assert.Empty(factory.Storage.PathsStartingWith($"{bob.CompanyId}/{alice.KnowledgeBaseId}/"));
    }

    [Fact]
    public async Task Document_is_not_reachable_through_another_knowledge_base_in_the_same_company()
    {
        var owner = await CreateOwnerWithDocumentAsync("Owner");
        var otherKb = await CreateKnowledgeBaseAsync(owner.Client, owner.CompanyId, "Other KB");
        var wrongPath = DocumentsPath(owner.CompanyId, otherKb.Id);

        var list = await owner.Client.GetFromJsonAsync<List<DocumentResponse>>(wrongPath, NodiaApiFactory.Json);
        var download = await owner.Client.GetAsync($"{wrongPath}/{owner.DocumentId}/content");
        var delete = await owner.Client.DeleteAsync($"{wrongPath}/{owner.DocumentId}");

        Assert.Empty(list!);
        Assert.Equal(HttpStatusCode.NotFound, download.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await owner.Client.GetAsync($"{DocumentsPath(owner.CompanyId, owner.KnowledgeBaseId)}/{owner.DocumentId}/content")).StatusCode);
    }

    [Fact]
    public async Task Owner_of_another_company_cannot_delete_even_as_owner()
    {
        var alice = await CreateOwnerWithDocumentAsync("Alice");
        var bob = await CreateOwnerWithDocumentAsync("Bob"); // Bob ÄR Owner – men i ett annat företag

        var response = await bob.Client.DeleteAsync(
            $"{DocumentsPath(alice.CompanyId, alice.KnowledgeBaseId)}/{alice.DocumentId}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.True(factory.Storage.Contains(KnowledgeDocument.BuildStoragePath(alice.CompanyId, alice.KnowledgeBaseId, alice.DocumentId)));
    }

    [Fact]
    public async Task Removed_member_loses_access_to_documents_immediately()
    {
        var owner = await CreateOwnerWithDocumentAsync("Owner");
        var (memberId, member) = await factory.CreateUserClientAsync();
        await AddMemberAsync(factory, owner.CompanyId, memberId);
        var contentPath = $"{DocumentsPath(owner.CompanyId, owner.KnowledgeBaseId)}/{owner.DocumentId}/content";
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync(contentPath)).StatusCode);

        await factory.ExecuteSqlAsync(
            "delete from public.company_memberships where company_id = @c and user_id = @u",
            ("c", owner.CompanyId), ("u", memberId));

        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync(contentPath)).StatusCode);
    }

    [Fact]
    public async Task Client_supplied_ids_and_paths_in_the_form_are_ignored()
    {
        var alice = await CreateOwnerWithDocumentAsync("Alice");
        var bob = await CreateOwnerWithDocumentAsync("Bob");
        var spoofedId = Guid.NewGuid();

        var form = FileForm(TestDocuments.Pdf(), "spoof.pdf");
        form.Add(new StringContent(bob.CompanyId.ToString()), "companyId");
        form.Add(new StringContent(bob.KnowledgeBaseId.ToString()), "knowledgeBaseId");
        form.Add(new StringContent(spoofedId.ToString()), "id");
        form.Add(new StringContent($"{bob.CompanyId}/{bob.KnowledgeBaseId}/{spoofedId}"), "storagePath");
        form.Add(new StringContent(bob.UserId.ToString()), "uploadedBy");
        var response = await alice.Client.PostAsync(DocumentsPath(alice.CompanyId, alice.KnowledgeBaseId), form);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<DocumentResponse>(NodiaApiFactory.Json))!;
        Assert.NotEqual(spoofedId, body.Id);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var stored = await db.KnowledgeDocuments.SingleAsync(d => d.Id == body.Id);
        Assert.Equal(alice.CompanyId, stored.CompanyId);
        Assert.Equal(alice.KnowledgeBaseId, stored.KnowledgeBaseId);
        Assert.Equal(alice.UserId, stored.UploadedBy);
        Assert.Equal(KnowledgeDocument.BuildStoragePath(alice.CompanyId, alice.KnowledgeBaseId, body.Id), stored.StoragePath);
        Assert.Empty(factory.Storage.PathsStartingWith($"{bob.CompanyId}/{bob.KnowledgeBaseId}/{spoofedId}"));
    }

    [Theory]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("not-a-guid")]
    [InlineData("..%2F..%2Fother")]
    [InlineData("%27%20or%201%3D1--")]
    public async Task Manipulated_document_id_gives_not_found(string documentId)
    {
        var owner = await CreateOwnerWithDocumentAsync("Owner");
        var path = DocumentsPath(owner.CompanyId, owner.KnowledgeBaseId);

        Assert.Equal(HttpStatusCode.NotFound, (await owner.Client.GetAsync($"{path}/{documentId}/content")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.Client.DeleteAsync($"{path}/{documentId}")).StatusCode);
    }

    private sealed record OwnerWithDocument(Guid UserId, HttpClient Client, Guid CompanyId, Guid KnowledgeBaseId, Guid DocumentId);

    private async Task<OwnerWithDocument> CreateOwnerWithDocumentAsync(string name)
    {
        var (userId, client) = await factory.CreateUserClientAsync();
        var company = await CreateCompanyAsync(client, $"{name} AB");
        var kb = await CreateKnowledgeBaseAsync(client, company.Id, $"{name} KB");
        var document = await UploadAsync(client, company.Id, kb.Id, TestDocuments.Pdf(name), $"{name}.pdf");
        return new OwnerWithDocument(userId, client, company.Id, kb.Id, document.Id);
    }
}
