using System.Net;

namespace NodiaApi.Storage;

/// <summary>
/// Lagringstjänsten svarade med ett fel eller gick inte att nå.
/// Meddelandet innehåller bara operation och HTTP-status – aldrig lagringsväg, nyckel eller
/// lagringstjänstens svarstext – så det är säkert att logga. Det ska ändå aldrig visas för klienten.
/// </summary>
public sealed class DocumentStorageException(string operation, HttpStatusCode? statusCode, Exception? inner = null)
    : Exception(
        statusCode is null
            ? $"Document storage {operation} failed."
            : $"Document storage {operation} failed with HTTP {(int)statusCode}.",
        inner)
{
    public string Operation { get; } = operation;

    public HttpStatusCode? StatusCode { get; } = statusCode;
}
