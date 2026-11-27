using System.IO;
using System.IO.Compression;
using System.Text;
using AccessibleDocWriter.Core.Docx;
using AccessibleDocWriter.Core.Model;

namespace AccessibleDocWriter.Tests;

public static class DocxTests
{
    internal static Dictionary<string, string> Parts(byte[] package)
    {
        using var zip = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read);
        return zip.Entries.ToDictionary(e => e.FullName, e =>
        {
            using var reader = new StreamReader(e.Open(), Encoding.UTF8);
            return reader.ReadToEnd();
        });
    }

    /// <summary>Everything a document says, as text, so two documents can be compared.</summary>
    internal static string Dump(Document doc)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{doc.Title}|{doc.Language}|{doc.Description}|{doc.Author}|{doc.Keywords}|{doc.Footer.ShowTitle}|{doc.Footer.ShowPageNumbers}");
        foreach (var (slot, image) in doc.Header.Slots())
        {
            sb.AppendLine($"header {slot}: {image.Data.Length} bytes, alt={image.Alt}, decorative={image.Decorative}");
        }

        foreach (var block in doc.Blocks.Where(b => !b.IsEmpty))
        {
            var copy = new Block { Kind = block.Kind, Level = block.Level, Inlines = block.Inlines, Image = block.Image };
            copy.Tidy();
            sb.Append(block.Kind).Append(' ').Append(block.Level).Append(": ");
            if (block.Image is { } picture)
            {
                sb.Append($"{picture.Data.Length} bytes, alt={picture.Alt}, decorative={picture.Decorative}, width={picture.WidthMm:0.0}");
            }

            foreach (var inline in copy.Inlines)
            {
                sb.Append('[').Append(inline.Text).Append(inline.Strong ? "|b" : "").Append(inline.Emphasis ? "|i" : "")
                  .Append(inline.Language is null ? "" : "|" + inline.Language).Append(inline.Link is null ? "" : "|" + inline.Link + "|" + inline.LinkDescription).Append(']');
            }

            sb.AppendLine();
        }

        return sb.ToString();
    }

    [Test]
    public static void A_document_comes_back_as_it_was_saved()
    {
        var doc = Samples.Full();
        doc.Footer.ShowTitle = false;
        foreach (var block in doc.Blocks.Where(b => b.Image is { WidthMm: null }))
        {
            block.Image!.WidthMm = 52.9; // a picture without a stated width comes back with the width it was written at
        }

        var result = DocxReader.Read(DocxWriter.Write(doc, Samples.Date), new StyleSheet());
        Assert.True(result.Report.OwnFile, "recognised as the app's own file");
        Assert.True(result.Report.IsLossless, "nothing changed, dropped or suggested: " + string.Join("; ", result.Report.Changed.Concat(result.Report.Dropped)));
        Assert.Equal(Dump(doc), Dump(result.Document));
    }

    [Test]
    public static void The_style_sheet_travels_in_the_files_own_styles()
    {
        var doc = Samples.Full();
        var sheet = doc.Styles;
        sheet.Font = "Arial";
        sheet.Paper = "Letter";
        sheet.MarginLeft = 30;
        sheet.MarginTop = 20;
        sheet.Heading(2).Color = "#003366";
        sheet.Heading(2).Size = 16;
        sheet.Heading(3).Font = "Georgia";
        sheet.Paragraph.LineHeight = 1.5;
        sheet.Paragraph.SpaceAfter = 10;
        sheet.Term.Italic = true;
        sheet.ListIndent = 24;
        sheet.DefinitionIndent = 30;
        sheet.Bullets[0] = BulletMark.Square;
        sheet.Numbers[1] = NumberMark.UpperRoman;
        sheet.LinkColor = "#004488";

        var back = DocxReader.Read(DocxWriter.Write(doc, Samples.Date), new StyleSheet { Font = "Something Else" }).Document.Styles;
        back.Name = sheet.Name;
        back.HeaderImageHeight = sheet.HeaderImageHeight;
        Assert.Equal(sheet.ToJson(), back.ToJson(), "style sheet");
    }

    [Test]
    public static void Word_finds_real_structure_in_the_file()
    {
        var parts = Parts(DocxWriter.Write(Samples.Full(), Samples.Date));
        string document = parts["word/document.xml"], styles = parts["word/styles.xml"], numbering = parts["word/numbering.xml"];

        Assert.Contains("<w:pStyle w:val=\"Heading1\" />", document);
        Assert.Contains("<w:pStyle w:val=\"Heading3\" />", document);
        Assert.Contains("w:styleId=\"Heading2\"><w:name w:val=\"heading 2\" />", styles, "the built-in heading style, by its built-in name");
        Assert.Contains("<w:outlineLvl w:val=\"1\" />", styles);
        Assert.Contains("<w:numPr><w:ilvl w:val=\"2\" /><w:numId w:val=", document, "a list item three levels deep");
        Assert.Contains("<w:numFmt w:val=\"bullet\" />", numbering);
        Assert.Contains("<w:numFmt w:val=\"lowerLetter\" />", numbering);
        Assert.Contains("<w:startOverride w:val=\"1\" />", numbering, "each numbered list starts at 1");
        Assert.Contains("<w:pStyle w:val=\"DefinitionTerm\" />", document);
        Assert.Contains("descr=\"Diagramm: drei Balken, der mittlere am höchsten\"", document);
        Assert.Contains("<adec:decorative", document, "the decorative picture is marked so");
        Assert.Contains("<wp:inline ", document, "pictures stand in line, which keeps their place in the reading order");
        Assert.Lacks("<wp:anchor", document);
        Assert.Contains("<w:lang w:val=\"en-GB\" />", document, "the foreign phrase carries its language");
        Assert.Contains("<w:hyperlink r:id=", document);
        Assert.Contains("w:tooltip=\"PDF Association: ISO 14289 (PDF/UA)\"", document);
        Assert.Contains("TargetMode=\"External\"", parts["word/_rels/document.xml.rels"]);
        Assert.Contains("<w:lang w:val=\"de-DE\"", styles, "the document's language is the default of all text");
        Assert.Contains("<dc:title>Barrierefreie Dokumente – ein Beispiel</dc:title>", parts["docProps/core.xml"]);
        Assert.Contains("<dc:language>de-DE</dc:language>", parts["docProps/core.xml"]);
        Assert.Contains(" PAGE ", parts["word/footer1.xml"]);
        Assert.Contains(" NUMPAGES ", parts["word/footer1.xml"]);
        Assert.Contains("Seite ", parts["word/footer1.xml"]);
        Assert.Contains("descr=\"Logo der Beispiel GmbH\"", parts["word/header1.xml"]);
        Assert.Lacks("<w:p />", document, "no empty paragraphs");
        Assert.Lacks("<w:p></w:p>", document);
        Assert.Lacks("w:br", document, "no page or line breaks");
    }

    [Test]
    public static void The_same_document_gives_the_same_file()
    {
        Assert.True(DocxWriter.Write(Samples.Full(), Samples.Date).AsSpan().SequenceEqual(DocxWriter.Write(Samples.Full(), Samples.Date)));
    }

    [Test]
    public static void A_picture_used_twice_is_stored_once()
    {
        var doc = new Document { Title = "Zwei", Language = "de-DE" };
        var logo = new DocImage { Data = Samples.Png(30, 30, 9, 9, 9), Alt = "Logo" };
        doc.Header.Left = logo;
        doc.Blocks.Add(new Block { Kind = BlockKind.Image, Image = logo });
        doc.Blocks.Add(new Block { Kind = BlockKind.Image, Image = logo });
        var parts = Parts(DocxWriter.Write(doc, Samples.Date));
        Assert.Equal(1, parts.Keys.Count(k => k.StartsWith("word/media/", StringComparison.Ordinal)));

        // The same file chosen a second time is the same picture: it is told by what is in it.
        doc.Blocks.Add(new Block { Kind = BlockKind.Image, Image = new DocImage { Data = Samples.Png(30, 30, 9, 9, 9), Alt = "Noch einmal" } });
        doc.Blocks.Add(new Block { Kind = BlockKind.Image, Image = new DocImage { Data = Samples.Png(30, 30, 1, 2, 3), Alt = "Ein anderes" } });
        parts = Parts(DocxWriter.Write(doc, Samples.Date));
        Assert.Equal(2, parts.Keys.Count(k => k.StartsWith("word/media/", StringComparison.Ordinal)));
    }

    [Test]
    public static void Text_that_xml_cannot_hold_is_cleaned()
    {
        var doc = new Document { Title = "Steuer\u0001zeichen", Language = "de-DE" };
        doc.Blocks.Add(new Block(BlockKind.Paragraph, "a\u0000b\tc\nd \uD83D halb & <ganz> \U0001F600"));
        var back = DocxReader.Read(DocxWriter.Write(doc, Samples.Date), new StyleSheet()).Document;
        Assert.Equal("Steuerzeichen", back.Title);
        Assert.Equal("ab c d  halb & <ganz> \U0001F600", back.Blocks[0].PlainText);
    }
}
