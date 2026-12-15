using System.Collections.Concurrent;
using NodiaApi.Storage;

namespace NodiaApi.Tests.Infrastructure;

/// <summary>
/// <see cref="IDocumentStorage"/> i minnet för integrationstesterna (Testcontainers kör inte
/// Supabase Storage). Beter sig som den riktiga implementationen: samma kontroll av lagringsvägar,
/// ingen överskrivning och idempotent borttagning. Kan dessutom fås att fallera, för att testa
/// hur API:t hanterar lagringsfel.
/// </summary>
public sealed class InMemoryDocumentStorage : IDocumentStorage
{
    private readonly ConcurrentDictionary<string, StoredObject> _objects = new();

    public sealed record StoredObject(byte[] Content, string ContentType);

    /// <summary>Sätts av ett test för att simulera att lagringstjänsten är nere.</summary>
    public Func<string, bool>? FailWhen { get; set; }

    public bool Contains(string storagePath) => _objects.ContainsKey(storagePath);

    public StoredObject? Get(string storagePath) => _objects.GetValueOrDefault(storagePath);

    /// <summary>Lagringsvägar under ett visst prefix, t.ex. "{companyId}/".</summary>
    public IReadOnlyList<string> PathsStartingWith(string prefix) =>
        _objects.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList();

    public async Task UploadAsync(string storagePath, Stream content, string contentType, CancellationToken ct)
    {
        DocumentStoragePath.EnsureValid(storagePath);
        ThrowIfFailing("upload");

        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, ct);
        if (!_objects.TryAdd(storagePath, new StoredObject(buffer.ToArray(), contentType)))
            throw new DocumentStorageException("upload", System.Net.HttpStatusCode.Conflict);
    }

    public Task<Stream?> OpenReadAsync(string storagePath, CancellationToken ct)
    {
        DocumentStoragePath.EnsureValid(storagePath);
        ThrowIfFailing("download");

        return Task.FromResult<Stream?>(
            _objects.TryGetValue(storagePath, out var stored) ? new MemoryStream(stored.Content, writable: false) : null);
    }

    public Task DeleteAsync(string storagePath, CancellationToken ct)
    {
        DocumentStoragePath.EnsureValid(storagePath);
        ThrowIfFailing("delete");

        _objects.TryRemove(storagePath, out _);
        return Task.CompletedTask;
    }

    private void ThrowIfFailing(string operation)
    {
        if (FailWhen?.Invoke(operation) == true)
            throw new DocumentStorageException(operation, System.Net.HttpStatusCode.ServiceUnavailable);
    }
}
