using NodiaApi.Knowledge;
using NodiaApi.Models;

namespace NodiaApi.Tests;

/// <summary>Sanering av klientens filnamn (används bara för visning och nedladdning).</summary>
public class DocumentFileNameTests
{
    [Theory]
    [InlineData("rapport.pdf", "rapport.pdf")]
    [InlineData("  Årsrapport 2026.docx  ", "Årsrapport 2026.docx")]
    [InlineData("../../etc/passwd.txt", "passwd.txt")]
    [InlineData("..\\..\\windows\\system.ini.txt", "system.ini.txt")]
    [InlineData(@"C:\Users\anna\Desktop\Avtal.pdf", "Avtal.pdf")]
    [InlineData("a<b>c:d\"e|f?g*h.txt", "a_b_c_d_e_f_g_h.txt")]
    [InlineData("tab\there\nnewline.txt", "tab here newline.txt")]
    [InlineData("many     spaces.pdf", "many spaces.pdf")]
    [InlineData("trailing dots.pdf...", "trailing dots.pdf")]
    [InlineData(".pdf", "document.pdf")]
    [InlineData("   .txt", "document.txt")]
    [InlineData("", "document")]
    [InlineData(null, "document")]
    [InlineData("README", "README")]
    public void Sanitizes_file_names(string? input, string expected) =>
        Assert.Equal(expected, DocumentFileName.Sanitize(input));

    [Fact]
    public void Removes_bidi_override_that_disguises_the_extension()
    {
        // "faktura\u202Etxt.exe" visas som "fakturaexe.txt" – men är en .exe.
        var sanitized = DocumentFileName.Sanitize("faktura\u202Etxt.exe");

        Assert.Equal("fakturatxt.exe", sanitized);
        Assert.Null(DocumentContentValidator.FileTypeFromExtension(sanitized));
    }

    [Fact]
    public void Removes_control_and_zero_width_characters()
    {
        Assert.Equal("abc.txt", DocumentFileName.Sanitize("a\u0000b\u200Bc\u0007.txt"));
    }

    [Fact]
    public void Long_names_are_truncated_but_keep_the_extension()
    {
        var sanitized = DocumentFileName.Sanitize(new string('x', 400) + ".docx");

        Assert.Equal(KnowledgeDocument.FileNameMaxLength, sanitized.Length);
        Assert.EndsWith(".docx", sanitized);
    }

    [Fact]
    public void Truncation_never_splits_a_surrogate_pair()
    {
        var sanitized = DocumentFileName.Sanitize(string.Concat(Enumerable.Repeat("😀", 200)) + ".txt");

        Assert.True(sanitized.Length <= KnowledgeDocument.FileNameMaxLength);
        Assert.EndsWith(".txt", sanitized);
        Assert.False(char.IsHighSurrogate(sanitized[^5]), "truncated inside a surrogate pair");
    }

    [Fact]
    public void A_very_long_fake_extension_is_treated_as_part_of_the_name()
    {
        var sanitized = DocumentFileName.Sanitize("a." + new string('x', 300));

        Assert.True(sanitized.Length <= KnowledgeDocument.FileNameMaxLength);
        Assert.Null(DocumentContentValidator.FileTypeFromExtension(sanitized));
    }
}
