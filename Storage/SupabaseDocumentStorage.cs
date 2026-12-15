using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Options;

namespace NodiaApi.Storage;

/// <summary>
/// <see cref="IDocumentStorage"/> mot Supabase Storage REST API (/storage/v1), via HttpClient.
///
/// Autentisering: secret key (sb_secret_…) i headern "apikey". Supabase API-gateway byter den
/// mot en kortlivad service_role-JWT, så vi skickar medvetet INGEN egen Authorization-header.
/// Nyckeln finns bara i den här klassens HttpClient och förekommer aldrig i loggar eller undantag.
///
/// Bucketen är privat; det finns inga Storage-policies för anon/authenticated, så filerna kan
/// bara nås med server-nyckeln – dvs. via det här API:t efter medlemskapskontroll.
/// </summary>
public sealed class SupabaseDocumentStorage : IDocumentStorage
{
    public const string HttpClientName = "SupabaseStorage";

    // Felkroppar från Storage läses bara för att känna igen "not found", aldrig mer än så här.
    private const int MaxErrorBodyChars = 1024;

    private readonly HttpClient _http;
    private readonly string _bucket;

    public SupabaseDocumentStorage(HttpClient http, IOptions<SupabaseStorageOptions> options)
    {
        // .Value kör valideringen (se Program.cs) – saknad/felaktig nyckel stoppas här med ett
        // tydligt meddelande som inte innehåller nyckelns värde.
        var settings = options.Value;

        _http = http;
        _http.BaseAddress = new Uri($"{settings.Url!.TrimEnd('/')}/storage/v1/");
        _http.DefaultRequestHeaders.Remove("apikey");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("apikey", settings.SecretKey);
        _bucket = settings.KnowledgeBucket;
    }

    public async Task UploadAsync(string storagePath, Stream content, string contentType, CancellationToken ct)
    {
        DocumentStoragePath.EnsureValid(storagePath);

        using var body = new StreamContent(content);
        body.Headers.ContentType = new MediaTypeHeaderValue(contentType);

        using var request = new HttpRequestMessage(HttpMethod.Post, ObjectUri(storagePath)) { Content = body };
        // Skriv aldrig över: varje dokument får ett nytt id och därmed en ny väg.
        request.Headers.Add("x-upsert", "false");

        using var response = await SendAsync(request, "upload", HttpCompletionOption.ResponseContentRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new DocumentStorageException("upload", response.StatusCode);
    }

    public async Task<Stream?> OpenReadAsync(string storagePath, CancellationToken ct)
    {
        DocumentStoragePath.EnsureValid(storagePath);

        using var request = new HttpRequestMessage(HttpMethod.Get, $"object/authenticated/{_bucket}/{storagePath}");
        // ResponseHeadersRead: filen strömmas vidare i stället för att buffras i minnet.
        var response = await SendAsync(request, "download", HttpCompletionOption.ResponseHeadersRead, ct);

        try
        {
            if (response.IsSuccessStatusCode)
            {
                var stream = await response.Content.ReadAsStreamAsync(ct);
                return new ResponseOwningStream(stream, response);
            }

            if (await IsNotFoundAsync(response, ct))
            {
                response.Dispose();
                return null;
            }

            throw new DocumentStorageException("download", response.StatusCode);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    public async Task DeleteAsync(string storagePath, CancellationToken ct)
    {
        DocumentStoragePath.EnsureValid(storagePath);

        // Bulk-endpointen är idempotent: ett objekt som redan saknas ger 200 med tom lista.
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"object/{_bucket}")
        {
            Content = JsonContent.Create(new { prefixes = new[] { storagePath } }),
        };

        using var response = await SendAsync(request, "delete", HttpCompletionOption.ResponseContentRead, ct);
        if (!response.IsSuccessStatusCode && !await IsNotFoundAsync(response, ct))
            throw new DocumentStorageException("delete", response.StatusCode);
    }

    private string ObjectUri(string storagePath) => $"object/{_bucket}/{storagePath}";

    private async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, string operation, HttpCompletionOption completion, CancellationToken ct)
    {
        try
        {
            return await _http.SendAsync(request, completion, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new DocumentStorageException(operation, statusCode: null, ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            // Timeout i HttpClient (inte att klienten avbröt requesten).
            throw new DocumentStorageException(operation, statusCode: null, ex);
        }
    }

    /// <summary>
    /// Storage svarar ibland 400 med {"statusCode":"404","error":"not_found"} i stället för 404.
    /// </summary>
    private static async Task<bool> IsNotFoundAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.StatusCode == HttpStatusCode.NotFound)
            return true;
        if (response.StatusCode != HttpStatusCode.BadRequest)
            return false;

        var body = await response.Content.ReadAsStringAsync(ct);
        if (body.Length > MaxErrorBodyChars)
            body = body[..MaxErrorBodyChars];
        return body.Contains("\"404\"", StringComparison.Ordinal)
            || body.Contains("not_found", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Ström som stänger HTTP-svaret (och släpper anslutningen) när den stängs.</summary>
    private sealed class ResponseOwningStream(Stream inner, HttpResponseMessage response) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => response.Content.Headers.ContentLength ?? throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => inner.Read(buffer);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            inner.ReadAsync(buffer, offset, count, ct);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            inner.ReadAsync(buffer, ct);

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                response.Dispose();
            }
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync();
            response.Dispose();
            await base.DisposeAsync();
        }
    }
}
