using System.IO.Compression;
using System.Text;
using NodiaApi.Knowledge;
using NodiaApi.Models;

namespace NodiaApi.Tests;

/// <summary>
/// Innehållsvalidering av uppladdade filer, inklusive skydd mot ZIP-bomber i DOCX.
/// Ren enhetstest – ingen databas.
/// </summary>
public class DocumentContentValidatorTests
{
    // ------------------------------------------------------------------ filtyp

    [Theory]
    [InlineData("a.pdf", DocumentFileType.Pdf)]
    [InlineData("A.PDF", DocumentFileType.Pdf)]
    [InlineData("rapport.Docx", DocumentFileType.Docx)]
    [InlineData("notes.txt", DocumentFileType.Txt)]
    public void Supported_extensions_are_recognized(string fileName, DocumentFileType expected) =>
        Assert.Equal(expected, DocumentContentValidator.FileTypeFromExtension(fileName));

    [Theory]
    [InlineData("a.doc")]
    [InlineData("a.docm")]
    [InlineData("a.exe")]
    [InlineData("a.pdf.exe")]
    [InlineData("a.html")]
    [InlineData("a.svg")]
    [InlineData("pdf")]
    [InlineData("a.")]
    public void Unsupported_extensions_are_rejected(string fileName) =>
        Assert.Null(DocumentContentValidator.FileTypeFromExtension(fileName));

    // ------------------------------------------------------------------ PDF

    [Fact]
    public void Valid_pdf_is_accepted() => Assert.Null(Validate(TestDocuments.Pdf(), DocumentFileType.Pdf));

    [Fact]
    public void Pdf_with_trailing_newlines_after_eof_is_accepted() =>
        Assert.Null(Validate([.. TestDocuments.Pdf(), .. "\r\n\r\n"u8.ToArray()], DocumentFileType.Pdf));

    public static TheoryData<byte[]> InvalidPdfs => new()
    {
        "MZ\x90\0 this is an exe"u8.ToArray(),
        "%PDF"u8.ToArray(),
        "%PDF-1.7 truncated without end marker"u8.ToArray(),
        " %PDF-1.7\n%%EOF"u8.ToArray(),
        "<html><script>alert(1)</script></html>"u8.ToArray(),
        TestDocuments.Docx(),
    };

    [Theory]
    [MemberData(nameof(InvalidPdfs))]
    public void Non_pdf_content_is_rejected_as_pdf(byte[] content) =>
        Assert.NotNull(Validate(content, DocumentFileType.Pdf));

    // ------------------------------------------------------------------ DOCX

    [Fact]
    public void Valid_docx_is_accepted() => Assert.Null(Validate(TestDocuments.Docx(), DocumentFileType.Docx));

    [Fact]
    public void Large_but_normal_docx_with_an_image_is_accepted()
    {
        // 3 MB slumpdata ≈ en bild: stor post men normal kompressionsgrad.
        var docx = TestDocuments.Docx(zip => TestDocuments.AddRandom(zip, "word/media/image1.png", 3 * 1024 * 1024));

        Assert.Null(Validate(docx, DocumentFileType.Docx));
    }

    public static TheoryData<string, byte[]> InvalidDocx => new()
    {
        { "pdf renamed", TestDocuments.Pdf() },
        { "text", "just some text"u8.ToArray() },
        { "zip header but garbage", [0x50, 0x4B, 0x03, 0x04, .. new byte[200]] },
        { "no main document", TestDocuments.Docx(includeMainDocument: false) },
        { "no content types", TestDocuments.Docx(includeContentTypes: false) },
        { "xlsx main part", TestDocuments.Docx(contentTypesXml: TestDocuments.ContentTypesXml(
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")) },
        { "macro-enabled (.docm)", TestDocuments.Docx(contentTypesXml: TestDocuments.ContentTypesXml(
            "application/vnd.ms-word.document.macroEnabled.main+xml")) },
        { "vbaProject.bin", TestDocuments.Docx(zip => TestDocuments.AddText(zip, "word/vbaProject.bin", "Attribute VB_Name")) },
        { "zip slip ..", TestDocuments.Docx(zip => TestDocuments.AddText(zip, "../evil.xml", "x")) },
        { "zip slip nested ..", TestDocuments.Docx(zip => TestDocuments.AddText(zip, "word/../../evil.xml", "x")) },
        { "absolute path", TestDocuments.Docx(zip => TestDocuments.AddText(zip, "/etc/evil.xml", "x")) },
        { "backslash path", TestDocuments.Docx(zip => TestDocuments.AddText(zip, "word\\evil.xml", "x")) },
        { "drive path", TestDocuments.Docx(zip => TestDocuments.AddText(zip, "C:/evil.xml", "x")) },
    };

    [Theory]
    [MemberData(nameof(InvalidDocx))]
    public void Invalid_docx_is_rejected(string description, byte[] content) =>
        Assert.True(Validate(content, DocumentFileType.Docx) is not null, $"{description} was accepted");

    [Fact]
    public void Zip_bomb_with_extreme_compression_ratio_is_rejected()
    {
        // 50 MB nollor packas till ~50 KB (kvot ≈ 1000) – filen är liten men exploderar vid uppackning.
        var bomb = TestDocuments.Docx(zip => TestDocuments.AddZeros(zip, "word/media/bomb.bin", 50L * 1024 * 1024));
        Assert.True(bomb.Length < 1024 * 1024, "the bomb itself should be small");

        var error = Validate(bomb, DocumentFileType.Docx);

        Assert.NotNull(error);
        Assert.Contains("compressed", error);
    }

    [Fact]
    public void Docx_whose_entries_unpack_to_more_than_the_total_limit_is_rejected()
    {
        // Var för sig under gränsen per post och kvot-gränsen (slumpdata), men tillsammans för stort
        // vore 250 MB+ i minnet. I stället: många poster med nollor strax under kvottröskeln (1 MB).
        var docx = TestDocuments.Docx(zip =>
        {
            for (var i = 0; i < 260; i++)
                TestDocuments.AddZeros(zip, $"word/media/part{i}.bin", DocumentUploadLimits.CompressionRatioThresholdBytes);
        });

        var error = Validate(docx, DocumentFileType.Docx);

        Assert.NotNull(error);
        Assert.Contains("too large when unpacked", error);
    }

    [Fact]
    public void Docx_with_too_many_entries_is_rejected()
    {
        var docx = TestDocuments.Docx(zip =>
        {
            for (var i = 0; i < DocumentUploadLimits.MaxDocxEntries; i++)
                TestDocuments.AddText(zip, $"word/parts/p{i}.xml", "<x/>");
        });

        var error = Validate(docx, DocumentFileType.Docx);

        Assert.NotNull(error);
        Assert.Contains("too many parts", error);
    }

    [Fact]
    public void Oversized_content_types_part_is_never_read_into_memory()
    {
        // [Content_Types].xml är den enda post som packas upp; den får vara högst 1 MB.
        var padding = new string(' ', DocumentUploadLimits.MaxContentTypesXmlBytes);
        var docx = TestDocuments.Docx(contentTypesXml: TestDocuments.ContentTypesXml() + padding);

        Assert.NotNull(Validate(docx, DocumentFileType.Docx));
    }

    // ------------------------------------------------------------------ TXT

    [Theory]
    [InlineData("Hello")]
    [InlineData("Räksmörgås – åäö ÅÄÖ € 😀")]
    [InlineData("Rad 1\r\nRad 2\n\tIndenterad")]
    public void Utf8_text_is_accepted(string text) =>
        Assert.Null(Validate(Encoding.UTF8.GetBytes(text), DocumentFileType.Txt));

    [Fact]
    public void Utf8_with_bom_is_accepted() =>
        Assert.Null(Validate([0xEF, 0xBB, 0xBF, .. "Hej"u8.ToArray()], DocumentFileType.Txt));

    [Fact]
    public void Multibyte_character_split_across_read_chunks_is_accepted()
    {
        // "ä" (C3 A4) hamnar exakt över gränsen mellan två 64 KB-block.
        var bytes = new byte[64 * 1024 + 10];
        bytes.AsSpan().Fill((byte)'a');
        bytes[64 * 1024 - 1] = 0xC3;
        bytes[64 * 1024] = 0xA4;

        Assert.Null(Validate(bytes, DocumentFileType.Txt));
    }

    public static TheoryData<string, byte[]> InvalidText => new()
    {
        { "invalid utf-8", [0x48, 0xC3, 0x28, 0x69] },
        { "truncated multibyte at end", [0x48, 0x69, 0xE2, 0x82] },
        { "latin-1 å", [0x48, 0xE5, 0x6A] },
        { "NUL byte", [0x48, 0x00, 0x69] },
        { "utf-16 LE bom", [0xFF, 0xFE, 0x48, 0x00] },
        { "utf-16 BE bom", [0xFE, 0xFF, 0x00, 0x48] },
        { "pdf binary", [.. "%PDF-1.7\n"u8.ToArray(), 0x00, 0xFF, 0xFE] },
        { "docx (zip)", TestDocuments.Docx() },
    };

    [Theory]
    [MemberData(nameof(InvalidText))]
    public void Non_utf8_or_binary_content_is_rejected_as_text(string description, byte[] content) =>
        Assert.True(Validate(content, DocumentFileType.Txt) is not null, $"{description} was accepted");

    // ------------------------------------------------------------------ helpers

    private static string? Validate(byte[] content, DocumentFileType type) =>
        DocumentContentValidator.Validate(new MemoryStream(content), type);
}
