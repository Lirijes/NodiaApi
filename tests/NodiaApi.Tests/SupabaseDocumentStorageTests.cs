using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using NodiaApi.Models;
using NodiaApi.Storage;

namespace NodiaApi.Tests;

/// <summary>
/// Enhetstester för Supabase Storage-klienten mot en stubbad HttpMessageHandler – inget nätverk.
/// Visar exakt vilka requests som skickas, att nyckeln bara går i "apikey", att felaktiga
/// lagringsvägar stoppas INNAN någon request skickas och att fel aldrig läcker nyckel eller väg.
/// </summary>
public class SupabaseDocumentStorageTests
{
    private const string SecretKey = "sb_secret_test_0123456789abcdef";
    private const string BaseUrl = "https://example.supabase.co";
    private static readonly string ValidPath =
        KnowledgeDocument.BuildStoragePath(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

    // ------------------------------------------------------------------ upload

    [Fact]
    public async Task Upload_posts_the_file_to_the_private_bucket_with_only_the_apikey_header()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var storage = CreateStorage(handler);

        await storage.UploadAsync(ValidPath, new MemoryStream("%PDF-1.7"u8.ToArray()), "application/pdf", default);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal($"{BaseUrl}/storage/v1/object/knowledge-documents/{ValidPath}", request.Uri);
        Assert.Equal(SecretKey, request.Headers["apikey"]);
        Assert.False(request.Headers.ContainsKey("Authorization")); // gatewayen sätter service_role-JWT:n
        Assert.Equal("false", request.Headers["x-upsert"]);
        Assert.Equal("application/pdf", request.ContentType);
        Assert.Equal("%PDF-1.7"u8.ToArray(), request.Body);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Upload_failure_throws_without_leaking_key_path_or_response_body(HttpStatusCode status)
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(status)
        {
            Content = new StringContent($"{{\"message\":\"secret detail for {ValidPath}\"}}"),
        });
        var storage = CreateStorage(handler);

        var ex = await Assert.ThrowsAsync<DocumentStorageException>(() =>
            storage.UploadAsync(ValidPath, new MemoryStream([1]), "application/pdf", default));

        Assert.Equal(status, ex.StatusCode);
        AssertDoesNotLeak(ex.ToString());
    }

    // ------------------------------------------------------------------ download

    [Fact]
    public async Task OpenRead_streams_the_object_from_the_authenticated_endpoint()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent("hello"u8.ToArray()),
        });
        var storage = CreateStorage(handler);

        await using var stream = await storage.OpenReadAsync(ValidPath, default);

        Assert.NotNull(stream);
        using var reader = new StreamReader(stream);
        Assert.Equal("hello", await reader.ReadToEndAsync());
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal($"{BaseUrl}/storage/v1/object/authenticated/knowledge-documents/{ValidPath}", request.Uri);
        Assert.Equal(SecretKey, request.Headers["apikey"]);
    }

    [Fact]
    public async Task Disposing_the_download_stream_releases_the_http_response()
    {
        var content = new TrackingContent("hello"u8.ToArray());
        var storage = CreateStorage(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = content }));

        var stream = await storage.OpenReadAsync(ValidPath, default);
        Assert.False(content.Disposed);
        await stream!.DisposeAsync();

        Assert.True(content.Disposed);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "")]
    [InlineData(HttpStatusCode.BadRequest, "{\"statusCode\":\"404\",\"error\":\"not_found\",\"message\":\"Object not found\"}")]
    public async Task OpenRead_returns_null_when_the_object_does_not_exist(HttpStatusCode status, string body)
    {
        var storage = CreateStorage(new StubHandler(_ =>
            new HttpResponseMessage(status) { Content = new StringContent(body) }));

        Assert.Null(await storage.OpenReadAsync(ValidPath, default));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "{\"statusCode\":\"400\",\"error\":\"invalid\"}")]
    [InlineData(HttpStatusCode.Forbidden, "")]
    [InlineData(HttpStatusCode.InternalServerError, "")]
    public async Task OpenRead_other_errors_throw(HttpStatusCode status, string body)
    {
        var storage = CreateStorage(new StubHandler(_ =>
            new HttpResponseMessage(status) { Content = new StringContent(body) }));

        var ex = await Assert.ThrowsAsync<DocumentStorageException>(() => storage.OpenReadAsync(ValidPath, default));

        Assert.Equal(status, ex.StatusCode);
        AssertDoesNotLeak(ex.ToString());
    }

    // ------------------------------------------------------------------ delete

    [Fact]
    public async Task Delete_removes_exactly_one_object_via_the_bulk_endpoint()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") });
        var storage = CreateStorage(handler);

        await storage.DeleteAsync(ValidPath, default);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Delete, request.Method);
        Assert.Equal($"{BaseUrl}/storage/v1/object/knowledge-documents", request.Uri);
        Assert.Equal(SecretKey, request.Headers["apikey"]);
        using var json = JsonDocument.Parse(request.Body!);
        var prefixes = json.RootElement.GetProperty("prefixes").EnumerateArray().Select(p => p.GetString()).ToList();
        Assert.Equal([ValidPath], prefixes);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "[]")] // fanns inte – Storage svarar 200 med tom lista
    [InlineData(HttpStatusCode.NotFound, "")]
    [InlineData(HttpStatusCode.BadRequest, "{\"statusCode\":\"404\",\"error\":\"not_found\"}")]
    public async Task Delete_is_idempotent(HttpStatusCode status, string body)
    {
        var storage = CreateStorage(new StubHandler(_ =>
            new HttpResponseMessage(status) { Content = new StringContent(body) }));

        await storage.DeleteAsync(ValidPath, default); // kastar inte
    }

    [Fact]
    public async Task Delete_server_error_throws()
    {
        var storage = CreateStorage(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)));

        var ex = await Assert.ThrowsAsync<DocumentStorageException>(() => storage.DeleteAsync(ValidPath, default));

        Assert.Equal(HttpStatusCode.InternalServerError, ex.StatusCode);
    }

    // ------------------------------------------------------------------ paths & network

    public static TheoryData<string?> InvalidPaths => new()
    {
        null,
        "",
        "../other-bucket/file",
        $"{ValidPath}/extra",
        $"{ValidPath}/../x",
        ValidPath.ToUpperInvariant(),
        ValidPath.Replace("/", "\\"),
        $"/{ValidPath}",
        $"{ValidPath}?download",
        $"{ValidPath}%2F..",
        $"{Guid.NewGuid()}/{Guid.NewGuid()}",
        $"{Guid.NewGuid():N}/{Guid.NewGuid():N}/{Guid.NewGuid():N}",
    };

    [Theory]
    [MemberData(nameof(InvalidPaths))]
    public async Task Invalid_storage_paths_are_rejected_before_any_request_is_sent(string? path)
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var storage = CreateStorage(handler);

        await Assert.ThrowsAsync<ArgumentException>(() => storage.UploadAsync(path!, new MemoryStream([1]), "text/plain", default));
        await Assert.ThrowsAsync<ArgumentException>(() => storage.OpenReadAsync(path!, default));
        await Assert.ThrowsAsync<ArgumentException>(() => storage.DeleteAsync(path!, default));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Network_errors_become_storage_exceptions_without_details()
    {
        var storage = CreateStorage(new StubHandler(_ =>
            throw new HttpRequestException($"connection refused to {BaseUrl} with {SecretKey}")));

        var ex = await Assert.ThrowsAsync<DocumentStorageException>(() => storage.DeleteAsync(ValidPath, default));

        Assert.Null(ex.StatusCode);
        Assert.DoesNotContain(SecretKey, ex.Message);
        Assert.DoesNotContain(ValidPath, ex.Message);
    }

    // ------------------------------------------------------------------ options

    [Fact]
    public void Valid_options_pass_validation()
    {
        Assert.Null(ValidOptions().Validate());
    }

    public static TheoryData<string?, string?, string, string> InvalidOptions => new()
    {
        { BaseUrl, null, "knowledge-documents", "SecretKey is missing" },
        { BaseUrl, "   ", "knowledge-documents", "SecretKey is missing" },
        { BaseUrl, "sb_publishable_abc123", "knowledge-documents", "must be a Supabase secret key" },
        { BaseUrl, "eyJhbGciOiJIUzI1NiJ9.legacy.jwt", "knowledge-documents", "must be a Supabase secret key" },
        { null, SecretKey, "knowledge-documents", "https URL" },
        { "http://example.supabase.co", SecretKey, "knowledge-documents", "https URL" },
        { BaseUrl, SecretKey, "../other", "bucket" },
        { BaseUrl, SecretKey, "Knowledge Documents", "bucket" },
    };

    [Theory]
    [MemberData(nameof(InvalidOptions))]
    public void Invalid_options_fail_with_a_message_that_never_contains_the_key(
        string? url, string? key, string bucket, string expected)
    {
        var options = new SupabaseStorageOptions { Url = url, SecretKey = key, KnowledgeBucket = bucket };

        var error = options.Validate();

        Assert.NotNull(error);
        Assert.Contains(expected, error);
        if (!string.IsNullOrWhiteSpace(key))
            Assert.DoesNotContain(key, error);
    }

    [Fact]
    public void Storage_cannot_be_created_with_invalid_options()
    {
        var options = new OptionsManager<SupabaseStorageOptions>(new OptionsFactory<SupabaseStorageOptions>(
            [new ConfigureOptions<SupabaseStorageOptions>(o => o.Url = BaseUrl)],
            [],
            [new SupabaseStorageOptionsValidator()]));

        var ex = Assert.Throws<OptionsValidationException>(() =>
            new SupabaseDocumentStorage(new HttpClient(new StubHandler(_ => new(HttpStatusCode.OK))), options));

        Assert.Contains("SecretKey is missing", ex.Message);
    }

    // ------------------------------------------------------------------ helpers

    private static SupabaseStorageOptions ValidOptions() =>
        new() { Url = BaseUrl, SecretKey = SecretKey, KnowledgeBucket = SupabaseStorageOptions.DefaultBucket };

    private static SupabaseDocumentStorage CreateStorage(StubHandler handler) =>
        new(new HttpClient(handler), Options.Create(ValidOptions()));

    private static void AssertDoesNotLeak(string text)
    {
        Assert.DoesNotContain(SecretKey, text);
        Assert.DoesNotContain(ValidPath, text);
        Assert.DoesNotContain("secret detail", text);
    }

    /// <summary>Det som faktiskt skickades – kopierat innan requesten/innehållet stängs.</summary>
    private sealed record CapturedRequest(
        HttpMethod Method, string Uri, Dictionary<string, string> Headers, string? ContentType, byte[]? Body);

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<CapturedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value));
            Requests.Add(new CapturedRequest(
                request.Method,
                request.RequestUri!.ToString(),
                headers,
                request.Content?.Headers.ContentType?.ToString(),
                request.Content is null ? null : await request.Content.ReadAsByteArrayAsync(ct)));
            return respond(request);
        }
    }

    private sealed class TrackingContent(byte[] bytes) : ByteArrayContent(bytes)
    {
        public bool Disposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}
