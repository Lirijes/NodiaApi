using System.Text;
using NodiaApi.Extraction;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace NodiaApi.Tests;

/// <summary>
/// Textutvinning ur PDF. Ren enhetstest – ingen databas, ingen lagring, inget nätverk.
/// Alla PDF:er byggs i koden (påhittade leverantörsdokument), inga binära fixtures i repot.
/// </summary>
public class PdfPigTextExtractorTests
{
    private readonly PdfPigTextExtractor _extractor = new();

    private Task<PdfTextExtractionResult> ExtractAsync(byte[] pdf, CancellationToken ct = default) =>
        _extractor.ExtractAsync(new MemoryStream(pdf), ct);

    // ------------------------------------------------------------------ lyckad utvinning

    [Fact]
    public async Task Text_and_page_count_are_extracted()
    {
        var pdf = BuildPdf(["Produktblad: Gnistra Kaffebryggare KB-200", "Leverantor: Fjallbacka Verktyg AB"]);

        var result = await ExtractAsync(pdf);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Error);
        Assert.Equal(1, result.PageCount);
        Assert.Contains("Produktblad: Gnistra Kaffebryggare KB-200", result.Text);
        Assert.Contains("Leverantor: Fjallbacka Verktyg AB", result.Text);
    }

    [Fact]
    public async Task Pages_are_returned_in_order_separated_by_a_blank_line()
    {
        var pdf = BuildPdf(["Sida ett"], ["Sida tva"], ["Sida tre"]);

        var result = await ExtractAsync(pdf);

        Assert.Equal(3, result.PageCount);
        Assert.Equal("Sida ett\n\nSida tva\n\nSida tre", result.Text);
    }

    [Fact]
    public async Task Swedish_characters_are_preserved()
    {
        var result = await ExtractAsync(WinAnsiPdf("Ursprungsland: Sverige, Växjö (åäö ÅÄÖ)"));

        Assert.True(result.IsSuccess);
        Assert.Equal("Ursprungsland: Sverige, Växjö (åäö ÅÄÖ)", result.Text);
    }

    [Fact]
    public async Task Non_seekable_stream_is_supported()
    {
        // Filer från Supabase Storage strömmas och är inte sökbara.
        var stream = new NonSeekableStream(new MemoryStream(BuildPdf(["Artikelnummer: NV-1001"])));

        var result = await _extractor.ExtractAsync(stream, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Contains("NV-1001", result.Text);
    }

    [Fact]
    public async Task The_callers_stream_is_left_open()
    {
        var stream = new MemoryStream(BuildPdf(["Text"]));

        await _extractor.ExtractAsync(stream, CancellationToken.None);

        Assert.True(stream.CanRead);
    }

    [Fact]
    public async Task Text_pages_are_kept_when_other_pages_are_scanned()
    {
        // Blandat dokument: texten utvinns, den skannade sidan bidrar inte med något.
        var pdf = BuildPdf([["Sida med text"], []], images: [false, true]);

        var result = await ExtractAsync(pdf);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.PageCount);
        Assert.Equal("Sida med text", result.Text);
    }

    // ------------------------------------------------------------------ tomma och skannade PDF:er

    [Fact]
    public async Task Pdf_with_only_blank_pages_is_empty()
    {
        var result = await ExtractAsync(BuildPdf([[], []]));

        Assert.Equal(PdfTextExtractionError.Empty, result.Error);
        Assert.Equal(2, result.PageCount);
        Assert.Equal("", result.Text);
    }

    [Fact]
    public async Task Pdf_with_only_whitespace_text_is_empty()
    {
        var result = await ExtractAsync(BuildPdf(["   ", "  "]));

        Assert.Equal(PdfTextExtractionError.Empty, result.Error);
    }

    [Fact]
    public async Task Scanned_pdf_with_images_but_no_text_has_no_text_layer()
    {
        var result = await ExtractAsync(BuildPdf([[], []], images: [true, true]));

        Assert.Equal(PdfTextExtractionError.NoTextLayer, result.Error);
        Assert.Equal(2, result.PageCount);
        Assert.Equal("", result.Text);
    }

    // ------------------------------------------------------------------ korrupta och skyddade filer

    public static TheoryData<byte[]> CorruptFiles => new()
    {
        Array.Empty<byte>(),
        RandomBytes(4096),
        "%PDF-1.7\n%%EOF\n"u8.ToArray(),
        "<html><script>alert(1)</script></html>"u8.ToArray(),
        TestDocuments.Pdf(), // ser ut som en PDF men saknar sidträd
        TestDocuments.Docx(),
        Truncated(BuildPdf(["Den har filen klipps av mitt i"])),
    };

    [Theory]
    [MemberData(nameof(CorruptFiles))]
    public async Task Corrupt_files_are_reported_as_corrupt(byte[] content)
    {
        var result = await ExtractAsync(content);

        Assert.Equal(PdfTextExtractionError.Corrupt, result.Error);
        Assert.Equal("", result.Text);
    }

    [Fact]
    public async Task Password_protected_pdf_is_reported_as_encrypted()
    {
        var result = await ExtractAsync(EncryptedPdf());

        Assert.Equal(PdfTextExtractionError.Encrypted, result.Error);
    }

    // ------------------------------------------------------------------ gränser

    [Fact]
    public async Task Pdf_with_the_maximum_number_of_pages_is_accepted()
    {
        var pages = Enumerable.Range(1, PdfTextExtractionLimits.MaxPages).Select(i => new[] { $"Sida {i}" }).ToArray();

        var result = await ExtractAsync(BuildPdf(pages));

        Assert.True(result.IsSuccess);
        Assert.Equal(PdfTextExtractionLimits.MaxPages, result.PageCount);
    }

    [Fact]
    public async Task Pdf_with_too_many_pages_is_rejected()
    {
        var pages = Enumerable.Range(1, PdfTextExtractionLimits.MaxPages + 1).Select(_ => new[] { "x" }).ToArray();

        var result = await ExtractAsync(BuildPdf(pages));

        Assert.Equal(PdfTextExtractionError.TooManyPages, result.Error);
        Assert.Equal(PdfTextExtractionLimits.MaxPages + 1, result.PageCount);
        Assert.Equal("", result.Text);
    }

    [Fact]
    public async Task Pdf_with_too_much_text_is_rejected()
    {
        // 13 sidor × 80 rader × 100 tecken ≈ 104 000 tecken > 100 000.
        var line = new string('A', 50) + " " + new string('B', 49);
        var page = Enumerable.Repeat(line, 80).ToArray();
        var pages = Enumerable.Repeat(page, 13).ToArray();

        var result = await ExtractAsync(BuildPdf(pages, fontSize: 5));

        Assert.Equal(PdfTextExtractionError.TooMuchText, result.Error);
        Assert.Equal(13, result.PageCount);
        Assert.Equal("", result.Text);
    }

    [Fact]
    public async Task Stream_larger_than_the_limit_is_rejected_without_reading_all_of_it()
    {
        // Oändlig, icke-sökbar ström: bevisar att läsningen har ett tak och inte förlitar sig på Length.
        var endless = new EndlessStream();

        var result = await _extractor.ExtractAsync(endless, CancellationToken.None);

        Assert.Equal(PdfTextExtractionError.TooLarge, result.Error);
        Assert.InRange(endless.BytesRead, PdfTextExtractionLimits.MaxFileBytes, PdfTextExtractionLimits.MaxFileBytes + 1024 * 1024);
    }

    [Fact]
    public async Task Seekable_stream_larger_than_the_limit_is_rejected_before_reading()
    {
        var stream = new LengthOnlyStream(PdfTextExtractionLimits.MaxFileBytes + 1);

        var result = await _extractor.ExtractAsync(stream, CancellationToken.None);

        Assert.Equal(PdfTextExtractionError.TooLarge, result.Error);
        Assert.Equal(0, stream.ReadCalls);
    }

    // ------------------------------------------------------------------ avbrott

    [Fact]
    public async Task Cancelled_token_throws_before_any_work()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ExtractAsync(BuildPdf(["Text"]), cts.Token));
    }

    [Fact]
    public async Task Cancellation_during_page_extraction_is_not_reported_as_a_corrupt_file()
    {
        // Avbryts precis när filen är inläst, dvs. under tolkningen av sidorna. Avbrottet får
        // inte fångas av "korrupt fil"-hanteringen utan ska nå anroparen.
        using var cts = new CancellationTokenSource();
        var stream = new CancelAtEndOfStream(new MemoryStream(BuildPdf(["Sida 1"], ["Sida 2"])), cts);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _extractor.ExtractAsync(stream, cts.Token));
    }

    // ------------------------------------------------------------------ normalisering

    [Theory]
    [InlineData("rad 1\r\nrad 2\rrad 3", "rad 1\nrad 2\nrad 3")]
    [InlineData("  inledande och avslutande  \n", "inledande och avslutande")]
    [InlineData("rad   \nnasta", "rad\nnasta")]
    [InlineData("stycke 1\n\n\n\n\nstycke 2", "stycke 1\n\nstycke 2")]
    [InlineData("noll\0tecken och \u0007klocka", "nolltecken och klocka")]
    [InlineData("kolumn\tkolumn", "kolumn\tkolumn")]
    [InlineData("\n \n\t\n", "")]
    public void Text_is_normalized(string input, string expected) =>
        Assert.Equal(expected, PdfPigTextExtractor.NormalizeText(input));

    // ------------------------------------------------------------------ testfiler

    /// <summary>En PDF med en sida per argument, varje sida med en rad per sträng.</summary>
    private static byte[] BuildPdf(string[] firstPage, params string[][] morePages) =>
        BuildPdf([firstPage, .. morePages]);

    /// <summary>
    /// En sida per element i <paramref name="pages"/>. <paramref name="images"/>[i] lägger en bild
    /// på sida i, som i en skannad PDF.
    /// </summary>
    private static byte[] BuildPdf(string[][] pages, double fontSize = 12, bool[]? images = null)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var pageCount = Math.Max(pages.Length, images?.Length ?? 0);

        for (var i = 0; i < pageCount; i++)
        {
            var page = builder.AddPage(PageSize.A4);
            var lines = i < pages.Length ? pages[i] : [];

            var y = 800.0;
            foreach (var line in lines)
            {
                page.AddText(line, fontSize, new PdfPoint(25, y), font);
                y -= fontSize * 1.8;
            }

            if (images is not null && i < images.Length && images[i])
                page.AddPng(OnePixelPng, new PdfRectangle(25, 25, 500, 700));
        }

        return builder.Build();
    }

    /// <summary>En 1×1 pixel PNG – räcker för att sidan ska innehålla en bild.</summary>
    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    /// <summary>
    /// En handskriven PDF med en rad text i Helvetica med WinAnsiEncoding (Latin-1), som har
    /// å/ä/ö. PdfPigs skrivare stöder bara standardkodningen, som saknar dem.
    /// </summary>
    private static byte[] WinAnsiPdf(string line)
    {
        var content = $"BT /F1 12 Tf 25 800 Td ({line}) Tj ET";
        return RawPdf(
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            $"<< /Length {Encoding.Latin1.GetByteCount(content)} >>\nstream\n{content}\nendstream",
        ]);
    }

    /// <summary>
    /// En handskriven PDF med Standard Security Handler (RC4, R2) vars nycklar inte matchar
    /// något lösenord – som ett dokument som kräver lösenord för att öppnas.
    /// </summary>
    private static byte[] EncryptedPdf()
    {
        const string id = "<00112233445566778899AABBCCDDEEFF>";
        return RawPdf(
            [
                "<< /Type /Catalog /Pages 2 0 R >>",
                "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] >>",
                $"<< /Filter /Standard /V 1 /R 2 /O <{new string('A', 64)}> /U <{new string('B', 64)}> /P -4 >>",
            ],
            trailerExtra: $"/Encrypt 4 0 R /ID [{id} {id}]");
    }

    /// <summary>
    /// Bygger en PDF av råa objekt (objekt 1 = katalogen) med korrekt xref-tabell.
    /// Kodas som Latin-1 så att varje tecken blir exakt en byte och offseten stämmer.
    /// </summary>
    private static byte[] RawPdf(string[] objects, string trailerExtra = "")
    {
        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        var xrefOffset = pdf.Length;
        pdf.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            pdf.Append($"{offset:D10} 00000 n \n");

        pdf.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R {trailerExtra} >>\n");
        pdf.Append($"startxref\n{xrefOffset}\n%%EOF\n");

        return Encoding.Latin1.GetBytes(pdf.ToString());
    }

    private static byte[] RandomBytes(int length)
    {
        var bytes = new byte[length];
        new Random(42).NextBytes(bytes);
        return bytes;
    }

    private static byte[] Truncated(byte[] pdf) => pdf[..(pdf.Length / 2)];

    // ------------------------------------------------------------------ test-strömmar

    /// <summary>Läsbar men inte sökbar – som en nedladdning från Storage.</summary>
    private class NonSeekableStream(Stream inner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>Ger nollor i all oändlighet och räknar hur mycket som lästs.</summary>
    private sealed class EndlessStream() : NonSeekableStream(Null)
    {
        public long BytesRead { get; private set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            Array.Clear(buffer, offset, count);
            BytesRead += count;
            return count;
        }
    }

    /// <summary>Sökbar ström som bara påstår en längd och räknar läsförsök.</summary>
    private sealed class LengthOnlyStream(long length) : NonSeekableStream(Null)
    {
        public int ReadCalls { get; private set; }
        public override bool CanSeek => true;
        public override long Length => length;
        public override long Position { get => 0; set { } }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ReadCalls++;
            return 0;
        }
    }

    /// <summary>Avbryter <paramref name="cts"/> när hela strömmen har lästs.</summary>
    private sealed class CancelAtEndOfStream(Stream inner, CancellationTokenSource cts) : NonSeekableStream(inner)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = base.Read(buffer, offset, count);
            if (read == 0)
                cts.Cancel();
            return read;
        }
    }
}
