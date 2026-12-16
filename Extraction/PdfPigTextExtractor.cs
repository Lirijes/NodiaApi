using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Exceptions;

namespace NodiaApi.Extraction;

/// <summary>
/// <see cref="IPdfTextExtractor"/> med PdfPig (NuGet-paketet "PdfPig", Apache-2.0, ren .NET-kod
/// utan native-beroenden).
///
/// Ordning – billiga kontroller först, så att en orimlig fil stoppas innan den kostar mycket:
///   1) storlek (läses med ett tak, även om strömmen inte anger sin längd)
///   2) sidantal (står i dokumentets sidträd – inget sidinnehåll behöver tolkas)
///   3) text sida för sida, med avbrottskontroll och textgräns efter varje sida
///
/// Begränsning: själva tolkningen av en enskild sida kan inte avbrytas mitt i (PdfPig tar
/// ingen CancellationToken). Avbrott sker därför mellan sidorna.
/// </summary>
public sealed class PdfPigTextExtractor : IPdfTextExtractor
{
    private const int ReadBufferBytes = 81_920;
    private const string PageSeparator = "\n\n";

    public async Task<PdfTextExtractionResult> ExtractAsync(Stream pdf, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        ct.ThrowIfCancellationRequested();

        var bytes = await ReadBoundedAsync(pdf, PdfTextExtractionLimits.MaxFileBytes, ct);
        if (bytes is null)
            return PdfTextExtractionResult.Failure(PdfTextExtractionError.TooLarge);
        if (bytes.Length == 0)
            return PdfTextExtractionResult.Failure(PdfTextExtractionError.Corrupt);

        return Extract(bytes, ct);
    }

    /// <summary>
    /// Den CPU-bundna delen. Synkron med flit: det finns inget att vänta på (ingen I/O), så
    /// async eller Task.Run skulle bara flytta samma arbete till en annan tråd i trådpoolen.
    /// </summary>
    private static PdfTextExtractionResult Extract(byte[] bytes, CancellationToken ct)
    {
        try
        {
            using var document = PdfDocument.Open(bytes, new ParsingOptions
            {
                // Tolerera små avvikelser från PDF-standarden – vanligt i verkliga dokument.
                UseLenientParsing = true,
                // Hoppa över text med trasiga/saknade typsnitt i stället för att kasta.
                SkipMissingFonts = true,
            });

            var pageCount = document.NumberOfPages;
            if (pageCount > PdfTextExtractionLimits.MaxPages)
                return PdfTextExtractionResult.Failure(PdfTextExtractionError.TooManyPages, pageCount);

            var text = new StringBuilder();
            var hasImages = false;

            // PdfPig numrerar sidor från 1.
            for (var pageNumber = 1; pageNumber <= pageCount; pageNumber++)
            {
                ct.ThrowIfCancellationRequested();

                var page = document.GetPage(pageNumber);

                // ContentOrderTextExtractor ger ord och radbrytningar i läsordning; page.Text
                // klistrar ofta ihop allt utan mellanslag.
                var pageText = NormalizeText(ContentOrderTextExtractor.GetText(page));

                if (pageText.Length > 0)
                {
                    if (text.Length > 0)
                        text.Append(PageSeparator);
                    text.Append(pageText);

                    // Kontrollera efter varje sida så att vi slutar läsa direkt när gränsen passeras.
                    if (text.Length > PdfTextExtractionLimits.MaxTextChars)
                        return PdfTextExtractionResult.Failure(PdfTextExtractionError.TooMuchText, pageCount);
                }
                else if (!hasImages)
                {
                    // Bara intressant för sidor utan text: bilder men ingen text = troligen skannad.
                    hasImages = page.GetImages().Any();
                }
            }

            if (text.Length == 0)
            {
                var error = hasImages ? PdfTextExtractionError.NoTextLayer : PdfTextExtractionError.Empty;
                return PdfTextExtractionResult.Failure(error, pageCount);
            }

            return PdfTextExtractionResult.Success(text.ToString(), pageCount);
        }
        catch (PdfDocumentEncryptedException)
        {
            return PdfTextExtractionResult.Failure(PdfTextExtractionError.Encrypted);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Filen är opålitlig indata och en parser kan kasta många olika undantag på en trasig
            // fil (PdfDocumentFormatException, men även t.ex. IndexOutOfRangeException). Alla
            // betyder samma sak för oss: filen går inte att läsa. Avbrott släpps igenom.
            return PdfTextExtractionResult.Failure(PdfTextExtractionError.Corrupt);
        }
    }

    /// <summary>
    /// Läser hela strömmen till minnet, men aldrig mer än <paramref name="maxBytes"/>.
    /// Returnerar null om strömmen är större. Fungerar även för strömmar som inte är sökbara
    /// och inte anger någon längd (som filer från Supabase Storage).
    /// </summary>
    private static async Task<byte[]?> ReadBoundedAsync(Stream source, long maxBytes, CancellationToken ct)
    {
        if (source.CanSeek && source.Length - source.Position > maxBytes)
            return null;

        using var buffer = new MemoryStream();
        var chunk = new byte[ReadBufferBytes];
        int read;
        while ((read = await source.ReadAsync(chunk, ct)) > 0)
        {
            // Avbryt så fort gränsen passeras – resten av strömmen läses aldrig.
            if (buffer.Length + read > maxBytes)
                return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    /// <summary>
    /// Städar utvunnen text: enhetliga radbrytningar (\n), inga styrtecken (utom \n och \t),
    /// inga avslutande blanksteg på rader, högst en tom rad i följd, inget blanksteg först/sist.
    /// Styrtecken tas bort eftersom de inte är läsbar text och t.ex. NUL inte kan lagras i
    /// PostgreSQL.
    /// </summary>
    public static string NormalizeText(string text)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        var result = new StringBuilder(text.Length);
        var emptyLinesInRow = 0;

        foreach (var line in lines)
        {
            var cleaned = new StringBuilder(line.Length);
            foreach (var c in line)
            {
                if (c == '\t' || !char.IsControl(c))
                    cleaned.Append(c);
            }

            var trimmed = cleaned.ToString().TrimEnd();
            if (trimmed.Length == 0)
            {
                emptyLinesInRow++;
                continue;
            }

            if (result.Length > 0)
                result.Append(emptyLinesInRow > 0 ? "\n\n" : "\n");
            result.Append(trimmed);
            emptyLinesInRow = 0;
        }

        return result.ToString().Trim();
    }
}
