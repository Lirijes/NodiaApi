using System.IO.Compression;
using System.Text;
using NodiaApi.Models;

namespace NodiaApi.Knowledge;

/// <summary>
/// Kontrollerar att en uppladdad fil verkligen ÄR det filändelsen påstår – klientens
/// Content-Type och filnamn räknas aldrig som bevis. MIME-typen bestäms av servern.
///
/// - PDF:  börjar med "%PDF-" och har "%%EOF" i slutet.
/// - DOCX: giltigt ZIP-arkiv (OOXML) med Word-huvuddokument, utan makron, inom gränserna
///         i <see cref="DocumentUploadLimits"/> (skydd mot ZIP-bomber).
/// - TXT:  giltig UTF-8 (BOM tillåten), inga NUL-tecken.
/// </summary>
public static class DocumentContentValidator
{
    public const string PdfContentType = "application/pdf";
    public const string DocxContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    public const string TxtContentType = "text/plain";

    private const string DocxMainPartContentType =
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml";

    private static readonly byte[] PdfHeader = "%PDF-"u8.ToArray();
    private static readonly byte[] PdfEof = "%%EOF"u8.ToArray();
    private static readonly byte[] ZipLocalFileHeader = [0x50, 0x4B, 0x03, 0x04]; // "PK\3\4"

    public static string ContentTypeFor(DocumentFileType type) => type switch
    {
        DocumentFileType.Pdf => PdfContentType,
        DocumentFileType.Docx => DocxContentType,
        DocumentFileType.Txt => TxtContentType,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    /// <summary>Filtyp utifrån filändelsen (skiftlägesokänsligt), eller null om den inte stöds.</summary>
    public static DocumentFileType? FileTypeFromExtension(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".pdf" => DocumentFileType.Pdf,
            ".docx" => DocumentFileType.Docx,
            ".txt" => DocumentFileType.Txt,
            _ => null,
        };

    /// <summary>
    /// Returnerar null om innehållet stämmer med <paramref name="type"/>, annars ett
    /// felmeddelande som kan visas för användaren. Strömmen måste vara sökbar; positionen
    /// återställs inte.
    /// </summary>
    public static string? Validate(Stream content, DocumentFileType type)
    {
        if (!content.CanSeek)
            throw new ArgumentException("The stream must be seekable.", nameof(content));

        content.Position = 0;
        return type switch
        {
            DocumentFileType.Pdf => ValidatePdf(content),
            DocumentFileType.Docx => ValidateDocx(content),
            DocumentFileType.Txt => ValidateTxt(content),
            _ => "Unsupported file type.",
        };
    }

    // ------------------------------------------------------------------ PDF

    private static string? ValidatePdf(Stream content)
    {
        const string invalid = "The file is not a valid PDF document.";

        if (!StartsWith(content, PdfHeader))
            return invalid;

        // PDF-standarden placerar %%EOF i slutet; läsare tolererar lite skräp efteråt.
        var tailLength = (int)Math.Min(1024, content.Length);
        content.Position = content.Length - tailLength;
        var tail = new byte[tailLength];
        content.ReadExactly(tail);

        return tail.AsSpan().IndexOf(PdfEof) >= 0 ? null : invalid;
    }

    // ------------------------------------------------------------------ DOCX

    private static string? ValidateDocx(Stream content)
    {
        const string invalid = "The file is not a valid Word (.docx) document.";

        if (!StartsWith(content, ZipLocalFileHeader))
            return invalid;
        content.Position = 0;

        try
        {
            // Read-läge på en sökbar ström läser bara den centrala katalogen – inget packas upp.
            using var zip = new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true);

            if (zip.Entries.Count > DocumentUploadLimits.MaxDocxEntries)
                return "The Word document contains too many parts.";

            long totalUncompressed = 0;
            ZipArchiveEntry? contentTypes = null;
            var hasMainDocument = false;

            foreach (var entry in zip.Entries)
            {
                var name = entry.FullName;

                // Konstiga sökvägar hör inte hemma i ett Word-dokument (och är klassiska zip-slip-försök).
                if (name.Length == 0 || name.StartsWith('/') || name.Contains('\\') || name.Contains(':') ||
                    name.Split('/').Any(segment => segment == ".."))
                    return invalid;

                if (entry.Length < 0 || entry.CompressedLength < 0 ||
                    entry.Length > DocumentUploadLimits.MaxDocxEntryUncompressedBytes)
                    return "The Word document is too large when unpacked.";

                totalUncompressed += entry.Length;
                if (totalUncompressed > DocumentUploadLimits.MaxDocxTotalUncompressedBytes)
                    return "The Word document is too large when unpacked.";

                if (entry.Length > DocumentUploadLimits.CompressionRatioThresholdBytes &&
                    entry.Length > (long)DocumentUploadLimits.MaxDocxCompressionRatio * Math.Max(1, entry.CompressedLength))
                    return "The Word document is compressed in a way that is not allowed.";

                // Makron: vbaProject.bin finns bara i makroaktiverade dokument (.docm).
                if (name.EndsWith("vbaProject.bin", StringComparison.OrdinalIgnoreCase))
                    return "Word documents with macros are not supported.";

                if (name == "[Content_Types].xml")
                    contentTypes = entry;
                else if (name == "word/document.xml")
                    hasMainDocument = true;
            }

            if (contentTypes is null || !hasMainDocument)
                return invalid;

            var contentTypesXml = ReadBounded(contentTypes, DocumentUploadLimits.MaxContentTypesXmlBytes);
            if (contentTypesXml is null)
                return invalid;

            // .docm/.dotm/.dotx har andra huvudtyper; bara vanliga .docx godkänns.
            if (contentTypesXml.Contains("macroEnabled", StringComparison.OrdinalIgnoreCase))
                return "Word documents with macros are not supported.";
            if (!contentTypesXml.Contains(DocxMainPartContentType, StringComparison.Ordinal))
                return invalid;

            return null;
        }
        catch (InvalidDataException)
        {
            return invalid; // trasigt eller krypterat arkiv
        }
    }

    /// <summary>
    /// Läser en post som UTF-8 men aldrig mer än <paramref name="maxBytes"/> uppackade bytes –
    /// oavsett vad posten påstår om sin storlek. null om den är större eller trasig.
    /// </summary>
    private static string? ReadBounded(ZipArchiveEntry entry, int maxBytes)
    {
        if (entry.Length > maxBytes)
            return null;

        using var stream = entry.Open();
        var buffer = new byte[maxBytes + 1];
        var total = 0;
        int read;
        while (total < buffer.Length && (read = stream.Read(buffer, total, buffer.Length - total)) > 0)
            total += read;

        return total > maxBytes ? null : Encoding.UTF8.GetString(buffer, 0, total);
    }

    // ------------------------------------------------------------------ TXT

    private static string? ValidateTxt(Stream content)
    {
        const string invalid = "The text file must be UTF-8 encoded plain text.";

        // UTF-16/32 med BOM är "text" men inte UTF-8 – avvisas med ett tydligt besked.
        Span<byte> start = stackalloc byte[4];
        var startLength = content.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
        if (startLength >= 2 && ((start[0] == 0xFF && start[1] == 0xFE) || (start[0] == 0xFE && start[1] == 0xFF)))
            return invalid;
        content.Position = 0;

        // Strikt avkodning i bitar: kastar på ogiltiga byte-sekvenser, även över bitgränser.
        var decoder = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetDecoder();
        var bytes = new byte[64 * 1024];
        var chars = new char[bytes.Length + 1];
        try
        {
            int read;
            while ((read = content.Read(bytes, 0, bytes.Length)) > 0)
            {
                if (bytes.AsSpan(0, read).IndexOf((byte)0) >= 0)
                    return invalid; // NUL-tecken = binärfil
                decoder.GetChars(bytes, 0, read, chars, 0, flush: false);
            }
            decoder.GetChars([], 0, 0, chars, 0, flush: true); // ofullständig sekvens i slutet
        }
        catch (DecoderFallbackException)
        {
            return invalid;
        }

        return null;
    }

    private static bool StartsWith(Stream content, ReadOnlySpan<byte> prefix)
    {
        content.Position = 0;
        Span<byte> buffer = stackalloc byte[prefix.Length];
        return content.ReadAtLeast(buffer, prefix.Length, throwOnEndOfStream: false) == prefix.Length
            && buffer.SequenceEqual(prefix);
    }
}
