using System.Globalization;
using System.Text;
using NodiaApi.Models;

namespace NodiaApi.Knowledge;

/// <summary>
/// Sanerar filnamnet som klienten skickar. Resultatet används BARA för visning och som
/// förslag vid nedladdning – aldrig i lagringsvägen.
/// </summary>
public static class DocumentFileName
{
    // Tecken som är otillåtna i filnamn på Windows/macOS och som ställer till det vid nedladdning.
    private const string ForbiddenChars = "<>:\"/\\|?*";

    /// <summary>Längsta filändelse som behandlas som en ändelse (".docx" = 5).</summary>
    private const int MaxExtensionLength = 10;

    public static string Sanitize(string? clientFileName)
    {
        var name = clientFileName ?? "";

        // Bara sista delen – klienter kan skicka hela sökvägar ("C:\Users\…\a.pdf", "../../a.pdf").
        var lastSeparator = name.LastIndexOfAny(['/', '\\']);
        if (lastSeparator >= 0)
            name = name[(lastSeparator + 1)..];

        var builder = new StringBuilder(name.Length);
        foreach (var rune in name.Normalize(NormalizationForm.FormC).EnumerateRunes())
        {
            // Tabb, radbrytning m.m. blir ett vanligt mellanslag (före kontrolltecken-rensningen).
            if (Rune.IsWhiteSpace(rune))
            {
                builder.Append(' ');
                continue;
            }

            var category = Rune.GetUnicodeCategory(rune);
            // Kontrolltecken och osynliga formattecken (t.ex. U+202E som vänder textriktningen
            // och kan få "fakturaxtt.exe" att se ut som "fakturaexe.txt") tas bort helt.
            if (category is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned)
                continue;
            if (rune.IsAscii && ForbiddenChars.Contains((char)rune.Value))
            {
                builder.Append('_');
                continue;
            }
            builder.Append(rune.ToString());
        }

        name = CollapseSpaces(builder.ToString()).Trim().TrimEnd('.');

        var extension = Path.GetExtension(name);
        if (extension.Length > MaxExtensionLength)
            extension = ""; // ingen riktig filändelse – hela namnet är basnamn
        var baseName = name[..^extension.Length].Trim();
        if (baseName.Length == 0)
            baseName = "document";

        // Korta av basnamnet så att hela namnet ryms och filändelsen behålls.
        var maxBase = KnowledgeDocument.FileNameMaxLength - extension.Length;
        if (baseName.Length > maxBase)
        {
            baseName = baseName[..maxBase];
            // Klipp aldrig mitt i ett surrogatpar.
            if (char.IsHighSurrogate(baseName[^1]))
                baseName = baseName[..^1];
            baseName = baseName.TrimEnd();
        }

        return baseName + extension;
    }

    private static string CollapseSpaces(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (c == ' ' && builder.Length > 0 && builder[^1] == ' ')
                continue;
            builder.Append(c);
        }
        return builder.ToString();
    }
}
