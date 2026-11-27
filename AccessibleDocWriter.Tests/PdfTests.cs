using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using AccessibleDocWriter.Core.Checks;
using AccessibleDocWriter.Core.Export;
using AccessibleDocWriter.Core.Layout;
using AccessibleDocWriter.Core.Model;

namespace AccessibleDocWriter.Tests;

public static class PdfTests
{
    private static string Build(Document doc) => Encoding.Latin1.GetString(PdfExport.Build(doc, Samples.Fonts, Samples.Producer, Samples.Date).Pdf);

    private static Document Small(params Block[] blocks)
    {
        var doc = new Document { Title = "Kurz", Language = "de-DE" };
        doc.Styles.Font = Samples.Family;
        doc.Blocks.AddRange(blocks);
        return doc;
    }

    /// <summary>Every page's drawing instructions, unpacked: the streams that hold text operators.</summary>
    private static List<string> ContentStreams(string pdf)
    {
        var streams = new List<string>();
        foreach (Match m in Regex.Matches(pdf, @"<< /Length (\d+) /Filter /FlateDecode >>\nstream\n"))
        {
            int start = m.Index + m.Length, length = int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            using var packed = new MemoryStream(Encoding.Latin1.GetBytes(pdf.Substring(start, length)));
            using var unpacked = new MemoryStream();
            using (var z = new ZLibStream(packed, CompressionMode.Decompress))
            {
                z.CopyTo(unpacked);
            }

            string text = Encoding.Latin1.GetString(unpacked.ToArray());
            if (text.Contains(" Tf\n", StringComparison.Ordinal) || text.Contains(" Do\n", StringComparison.Ordinal))
            {
                streams.Add(text);
            }
        }

        return streams;
    }

    private static int CountOf(string whole, string part) => Regex.Matches(whole, Regex.Escape(part)).Count;

    [Test]
    public static void The_file_carries_both_conformance_marks_and_what_they_require()
    {
        string pdf = Build(Samples.Full());
        Assert.True(pdf.StartsWith("%PDF-1.7\n%", StringComparison.Ordinal), "header");
        Assert.Contains("<pdfuaid:part>1</pdfuaid:part>", pdf);
        Assert.Contains("<pdfaid:part>2</pdfaid:part>", pdf);
        Assert.Contains("<pdfaid:conformance>A</pdfaid:conformance>", pdf);
        Assert.Contains("<pdfaSchema:prefix>pdfuaid</pdfaSchema:prefix>", pdf, "PDF/A needs the PDF/UA schema described");
        Assert.Contains("/MarkInfo << /Marked true >>", pdf);
        Assert.Contains("/Lang (de-DE)", pdf);
        Assert.Contains("/ViewerPreferences << /DisplayDocTitle true >>", pdf);
        Assert.Contains("/Type /StructTreeRoot", pdf);
        Assert.Contains("/S /GTS_PDFA1", pdf);
        Assert.Contains("/OutputConditionIdentifier (sRGB IEC61966-2.1)", pdf);
        Assert.Contains("<dc:title><rdf:Alt><rdf:li xml:lang=\"x-default\">Barrierefreie Dokumente", pdf);
        Assert.Contains("/CreationDate (D:20261126000000Z)", pdf);
        Assert.Contains("<xmp:CreateDate>2026-11-26T00:00:00Z</xmp:CreateDate>", pdf);
        Assert.Lacks("/Encrypt", pdf);
        Assert.True(pdf.EndsWith("%%EOF\n", StringComparison.Ordinal), "end of file");
    }

    [Test]
    public static void The_same_document_gives_the_same_bytes()
    {
        Assert.Equal(Build(Samples.Full()), Build(Samples.Full()));
    }

    [Test]
    public static void Every_kind_of_block_has_its_structure_element()
    {
        string pdf = Build(Samples.Full());
        Assert.Equal(1, CountOf(pdf, "/S /Document "));
        Assert.Equal(1, CountOf(pdf, "/S /H1 "));
        Assert.Equal(6, CountOf(pdf, "/S /H2 "));
        Assert.Equal(1, CountOf(pdf, "/S /Table "));
        Assert.Equal(1, CountOf(pdf, "/S /Caption "));
        Assert.Equal(4, CountOf(pdf, "/S /TR "));
        Assert.Equal(7, CountOf(pdf, "/S /TH "));
        Assert.Equal(9, CountOf(pdf, "/S /TD "));
        Assert.Equal(1, CountOf(pdf, "/S /H3 "));
        Assert.Equal(16, CountOf(pdf, "/S /P "), "two written paragraphs and fourteen of filler; the empty one is not there");
        Assert.Equal(6, CountOf(pdf, "/S /L "), "bullets with two nested lists, numbers with one, and the definitions");
        Assert.Equal(12, CountOf(pdf, "/S /LI "));
        Assert.Equal(12, CountOf(pdf, "/S /Lbl "), "three terms in two labels");
        Assert.Equal(12, CountOf(pdf, "/S /LBody "));
        Assert.Contains("/ListNumbering /Disc", pdf);
        Assert.Contains("/ListNumbering /Circle", pdf);
        Assert.Contains("/ListNumbering /Square", pdf);
        Assert.Contains("/ListNumbering /Decimal", pdf);
        Assert.Contains("/ListNumbering /LowerAlpha", pdf);
        Assert.Contains("/ListNumbering /None", pdf);
        Assert.Equal(1, CountOf(pdf, "/S /Figure "), "the decorative pictures are no figures");
        Assert.Contains("/A << /O /Layout /Placement /Block /BBox [", pdf);
        Assert.Equal(1, CountOf(pdf, "/S /Span "));
        Assert.Contains("/Lang (en-GB)", pdf);
        Assert.Equal(2, CountOf(pdf, "/S /Link "));
        Assert.Equal(8, CountOf(pdf, "/Dest ["), "eight bookmarks, one per heading");
        Assert.Contains("/PageMode /UseOutlines", pdf);
    }

    [Test]
    public static void No_structure_element_is_empty()
    {
        string pdf = Build(Samples.Full());
        Assert.Lacks("/K []", pdf, "an element without content would be an empty tag");
        foreach (Match m in Regex.Matches(pdf, @"/Type /StructElem /S /(\w+) [^\n]*"))
        {
            Assert.True(m.Value.Contains("/K [", StringComparison.Ordinal), m.Groups[1].Value + " has children or content");
        }
    }

    [Test]
    public static void Everything_drawn_is_tagged_or_an_artifact()
    {
        string pdf = Build(Samples.Full());
        var pages = ContentStreams(pdf);
        Assert.True(pages.Count >= 2, "the sample runs onto a second page with any font");
        foreach (var page in pages)
        {
            int depth = 0, tagged = 0;
            foreach (var line in page.Split('\n'))
            {
                if (line.EndsWith(" BDC", StringComparison.Ordinal) || line.EndsWith(" BMC", StringComparison.Ordinal))
                {
                    depth++;
                    tagged += line.Contains("/MCID", StringComparison.Ordinal) ? 1 : 0;
                }
                else if (line == "EMC")
                {
                    depth--;
                }
                else if (line.EndsWith(" TJ", StringComparison.Ordinal) || line.EndsWith(" Do", StringComparison.Ordinal) || line == "f")
                {
                    Assert.True(depth > 0, "painted outside marked content: " + line);
                }
            }

            Assert.Equal(0, depth, "marked content is balanced");
            Assert.True(tagged > 0, "a page has tagged content");
            Assert.Contains("/Artifact << /Type /Pagination /Subtype /Footer >> BDC", page);
            Assert.Contains("/Artifact << /Type /Pagination /Subtype /Header >> BDC", page);
        }

        Assert.Contains("/Artifact BMC", pages[0], "the links' underlines are decoration");
    }

    [Test]
    public static void Links_are_annotations_tied_to_their_element()
    {
        string pdf = Build(Samples.Full());
        Assert.Equal(2, CountOf(pdf, "/Subtype /Link"));
        Assert.Equal(2, CountOf(pdf, "/Type /OBJR"));
        Assert.Contains("/URI (https://pdfa.org/resource/iso-14289-pdfua/)", pdf);
        Assert.Contains("/URI (mailto:info@example.org)", pdf);
        Assert.Contains("/Contents (PDF Association: ISO 14289 \\(PDF/UA\\))", pdf, "the description given");
        Assert.Contains("/Contents (info@example.org)", pdf, "without one, the link's own words");
        Assert.Equal(2, CountOf(pdf, "/StructParent "));
        Assert.Contains("/Tabs /S", pdf);
        Assert.Contains("/F 4", pdf);
    }

    [Test]
    public static void A_link_that_wraps_is_one_element_with_an_area_per_line()
    {
        var doc = Small(new Block(BlockKind.Heading, "Link", 1),
            Samples.Para(Samples.Run(new string('x', 60) + " "), Samples.Run("ein sehr langer Linktext der sicher über das Zeilenende hinaus in die nächste Zeile läuft", link: "https://example.org/")));
        string pdf = Build(doc);
        Assert.Equal(1, CountOf(pdf, "/S /Link "), "one element, however many lines");
        Assert.True(CountOf(pdf, "/Subtype /Link") >= 2, "an area on each line the link is on");
        Assert.Equal(CountOf(pdf, "/Subtype /Link"), CountOf(pdf, "/Type /OBJR"), "every area is tied to the element");
    }

    [Test]
    public static void Fonts_are_embedded_with_their_text()
    {
        string pdf = Build(Samples.Full());
        Assert.True(CountOf(pdf, "/Subtype /Type0") >= 2, "regular and bold at least");
        Assert.Equal(CountOf(pdf, "/Subtype /Type0"), CountOf(pdf, "/ToUnicode "));
        Assert.Equal(CountOf(pdf, "/Type /FontDescriptor"), CountOf(pdf, "/FontFile2 ") + CountOf(pdf, "/FontFile3 "));
        Assert.Contains("/Encoding /Identity-H", pdf);
    }

    [Test]
    public static void Pictures_are_stored_once_and_transparency_apart()
    {
        var doc = Small(new Block(BlockKind.Heading, "Bilder", 1));
        var logo = new DocImage { Data = Samples.Png(40, 40, 1, 2, 3, alpha: true), Alt = "Logo" };
        doc.Header.Left = logo;
        doc.Blocks.Add(new Block { Kind = BlockKind.Image, Image = logo });
        doc.Blocks.Add(new Block { Kind = BlockKind.Image, Image = new DocImage { Data = ModelTests.Jpeg(3), Alt = "Foto" } });
        string pdf = Build(doc);
        Assert.Equal(1, CountOf(pdf, "/SMask "));
        Assert.Equal(3, CountOf(pdf, "/Subtype /Image"), "the logo, its mask and the photo");
        Assert.Equal(1, CountOf(pdf, "/Filter /DCTDecode"), "a JPEG goes in as it is");
        Assert.Equal(2, CountOf(pdf, "/S /Figure "));
        Assert.Lacks("/Interpolate", pdf);

        // The same file chosen a second time is the same picture: it is told by what is in it, and written once.
        doc.Blocks.Add(new Block { Kind = BlockKind.Image, Image = new DocImage { Data = Samples.Png(40, 40, 1, 2, 3, alpha: true), Alt = "Noch einmal" } });
        pdf = Build(doc);
        Assert.Equal(3, CountOf(pdf, "/Subtype /Image"), "no further picture");
        Assert.Equal(3, CountOf(pdf, "/S /Figure "));
    }

    [Test]
    public static void A_document_with_something_to_fix_is_not_written()
    {
        var doc = Small(new Block(BlockKind.Heading, "Zwei", 2));
        doc.Title = string.Empty;
        var ex = Assert.Throws<PdfExportException>(() => Build(doc));
        Assert.Equal(2, ex.Issues.Count);
        Assert.Contains("2 things", ex.Message);
    }

    [Test]
    public static void A_character_no_font_can_draw_stops_the_export()
    {
        var doc = Small(new Block(BlockKind.Heading, "Zeichen", 1), new Block(BlockKind.Paragraph, "Unbekannt: \u0378."));
        var ex = Assert.Throws<PdfExportException>(() => Build(doc));
        Assert.Contains("U+0378", ex.Message); // a code point no character has been assigned to
    }

    [Test]
    public static void An_empty_document_is_one_page_with_a_document_element()
    {
        var doc = Small();
        doc.Footer.ShowTitle = doc.Footer.ShowPageNumbers = false;
        var (pdf, report) = PdfExport.Build(doc, Samples.Fonts, Samples.Producer, null);
        string text = Encoding.Latin1.GetString(pdf);
        Assert.Equal(1, report.Pages);
        Assert.Equal(1, CountOf(text, "/S /Document "));
        Assert.Lacks("/CreationDate", text, "no date asked, none written");
        Assert.Lacks("/Outlines", text);
    }

    [Test]
    public static void Text_comes_back_out_as_it_went_in()
    {
        var doc = Small(new Block(BlockKind.Heading, "Ärger mit Größe", 1), new Block(BlockKind.Paragraph, "10\u00A0km – „so“ … 5 €"));
        string pdf = Build(doc);
        string map = string.Join('\n', Regex.Matches(pdf, @"<< /Length (\d+) /Filter /FlateDecode >>\nstream\n").Select(m =>
        {
            int start = m.Index + m.Length, length = int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            using var packed = new MemoryStream(Encoding.Latin1.GetBytes(pdf.Substring(start, length)));
            using var unpacked = new MemoryStream();
            using (var z = new ZLibStream(packed, CompressionMode.Decompress))
            {
                z.CopyTo(unpacked);
            }

            return Encoding.Latin1.GetString(unpacked.ToArray());
        }).Where(s => s.Contains("beginbfchar", StringComparison.Ordinal)));
        foreach (char c in "Äöß–„“…€")
        {
            Assert.Contains("<" + ((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture) + ">", map, "the glyph-to-text table has " + c);
        }
    }

    [Test]
    public static void A_family_without_bold_or_italic_is_imitated_not_dropped()
    {
        // A folder with only the regular face of the family: strong and emphasis must still show.
        string folder = Path.Combine(Path.GetTempPath(), "adw-fonts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var regular = Samples.Fonts.Find(Samples.Family, false, false)!.Value.Face;
            File.Copy(regular.Path, Path.Combine(folder, Path.GetFileName(regular.Path)));
            var only = AccessibleDocWriter.Core.Fonts.FontLibrary.In(folder);
            Assert.True(only.Find(Samples.Family, true, true) is { FakeBold: true, FakeItalic: true }, "both are imitated");

            var doc = Small(new Block(BlockKind.Heading, "Fett", 1), Samples.Para(Samples.Run("normal "), Samples.Run("kursiv", emphasis: true)));
            var (pdf, report) = PdfExport.Build(doc, only, Samples.Producer, Samples.Date);
            var page = ContentStreams(Encoding.Latin1.GetString(pdf)).Single();
            Assert.Contains("2 Tr", page, "bold: filled and outlined");
            Assert.Contains("1 0 0.2126 1 ", page, "italic: slanted");
            Assert.Equal(1, report.Fonts.Count, "one font file does all three");
            Assert.True(report.Notes.Any(n => n.Contains("imitated", StringComparison.Ordinal)), "and the report says so");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    public static void The_page_follows_the_style_sheet()
    {
        var doc = Small(new Block(BlockKind.Paragraph, "Brief"));
        doc.Styles.Paper = "Letter";
        Assert.Contains("/MediaBox [0 0 612 792]", Build(doc));
    }
}
