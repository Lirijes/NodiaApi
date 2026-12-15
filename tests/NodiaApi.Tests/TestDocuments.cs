using System.IO.Compression;
using System.Text;

namespace NodiaApi.Tests;

/// <summary>Minimala men giltiga testfiler, byggda i koden – inga binära fixtures i repot.</summary>
internal static class TestDocuments
{
    public const string DocxMainContentType =
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml";

    public static byte[] Pdf(string body = "Hello") => Encoding.ASCII.GetBytes(
        $"%PDF-1.7\n1 0 obj\n<< /Type /Catalog >>\nendobj\n% {body}\ntrailer\n<< /Root 1 0 R >>\n%%EOF\n");

    public static byte[] Txt(string text = "Hello, Knowledge!") => Encoding.UTF8.GetBytes(text);

    public static string ContentTypesXml(string mainContentType = DocxMainContentType) => $"""
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
          <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
          <Default Extension="xml" ContentType="application/xml"/>
          <Override PartName="/word/document.xml" ContentType="{mainContentType}"/>
        </Types>
        """;

    /// <summary>Ett minimalt .docx (OOXML). <paramref name="customize"/> kan lägga till poster.</summary>
    public static byte[] Docx(
        Action<ZipArchive>? customize = null, string? contentTypesXml = null, bool includeMainDocument = true,
        bool includeContentTypes = true)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            if (includeContentTypes)
                AddText(zip, "[Content_Types].xml", contentTypesXml ?? ContentTypesXml());
            AddText(zip, "_rels/.rels", """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/>
                </Relationships>
                """);
            if (includeMainDocument)
            {
                AddText(zip, "word/document.xml", """
                    <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                    <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
                      <w:body><w:p><w:r><w:t>Hello, Knowledge!</w:t></w:r></w:p></w:body>
                    </w:document>
                    """);
            }
            customize?.Invoke(zip);
        }
        return buffer.ToArray();
    }

    public static void AddText(ZipArchive zip, string name, string text)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
        writer.Write(text);
    }

    /// <summary>En post med <paramref name="bytes"/> nollor – komprimeras extremt bra (ZIP-bomb).</summary>
    public static void AddZeros(ZipArchive zip, string name, long bytes)
    {
        using var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        var chunk = new byte[1024 * 1024];
        for (long written = 0; written < bytes; written += chunk.Length)
            stream.Write(chunk, 0, (int)Math.Min(chunk.Length, bytes - written));
    }

    /// <summary>En post med slumpdata (komprimeras inte) – som en bild i ett vanligt dokument.</summary>
    public static void AddRandom(ZipArchive zip, string name, int bytes)
    {
        var data = new byte[bytes];
        new Random(42).NextBytes(data);
        using var stream = zip.CreateEntry(name).Open();
        stream.Write(data);
    }
}
