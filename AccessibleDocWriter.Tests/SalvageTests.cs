using System.IO;
using System.IO.Compression;
using System.Text;
using AccessibleDocWriter.Core.Docx;
using AccessibleDocWriter.Core.Model;

namespace AccessibleDocWriter.Tests;

/// <summary>Documents as other programs write them, built by hand, and what the app makes of them.</summary>
public static class SalvageTests
{
    private const string W = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" " +
                             "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" " +
                             "xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\" xmlns:v=\"urn:schemas-microsoft-com:vml\"";

    private const string ContentTypes =
        "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
        "<Default Extension=\"xml\" ContentType=\"application/xml\"/><Default Extension=\"png\" ContentType=\"image/png\"/><Default Extension=\"emf\" ContentType=\"image/x-emf\"/>" +
        "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>";

    private const string RootRels =
        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
        "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/></Relationships>";

    private const string Styles =
        "<w:styles " + W + "><w:docDefaults><w:rPrDefault><w:rPr><w:sz w:val=\"22\"/><w:lang w:val=\"de-DE\"/></w:rPr></w:rPrDefault></w:docDefaults>" +
        "<w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Standard\"><w:name w:val=\"Normal\"/></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"berschrift1\"><w:name w:val=\"heading 1\"/><w:basedOn w:val=\"Standard\"/><w:pPr><w:outlineLvl w:val=\"0\"/></w:pPr><w:rPr><w:b/></w:rPr></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"Unter\"><w:name w:val=\"Meine Unterüberschrift\"/><w:basedOn w:val=\"berschrift1\"/><w:pPr><w:outlineLvl w:val=\"2\"/></w:pPr></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"Titel\"><w:name w:val=\"Title\"/></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"Liste\"><w:name w:val=\"List Bullet\"/><w:pPr><w:numPr><w:numId w:val=\"1\"/></w:numPr></w:pPr></w:style></w:styles>";

    private const string Numbering =
        "<w:numbering " + W + "><w:abstractNum w:abstractNumId=\"5\"><w:lvl w:ilvl=\"0\"><w:numFmt w:val=\"bullet\"/></w:lvl><w:lvl w:ilvl=\"1\"><w:numFmt w:val=\"bullet\"/></w:lvl></w:abstractNum>" +
        "<w:abstractNum w:abstractNumId=\"6\"><w:lvl w:ilvl=\"0\"><w:numFmt w:val=\"decimal\"/></w:lvl><w:lvl w:ilvl=\"4\"><w:numFmt w:val=\"lowerRoman\"/></w:lvl></w:abstractNum>" +
        "<w:num w:numId=\"1\"><w:abstractNumId w:val=\"5\"/></w:num><w:num w:numId=\"2\"><w:abstractNumId w:val=\"6\"/></w:num></w:numbering>";

    private static string P(string inner, string properties = "") => "<w:p>" + (properties.Length > 0 ? "<w:pPr>" + properties + "</w:pPr>" : "") + inner + "</w:p>";

    private static string R(string text, string properties = "") =>
        "<w:r>" + (properties.Length > 0 ? "<w:rPr>" + properties + "</w:rPr>" : "") + "<w:t xml:space=\"preserve\">" + text + "</w:t></w:r>";

    private static string Style(string id) => "<w:pStyle w:val=\"" + id + "\"/>";

    private static string List(int numId, int level) => $"<w:numPr><w:ilvl w:val=\"{level}\"/><w:numId w:val=\"{numId}\"/></w:numPr>";

    private static string Drawing(string relation, string attributes, bool floating = false)
    {
        string kind = floating ? "anchor" : "inline";
        return $"<w:r><w:drawing><wp:{kind}><wp:extent cx=\"1800000\" cy=\"900000\"/><wp:docPr id=\"1\" name=\"Bild\" {attributes}/>" +
               $"<a:graphic><a:graphicData><a:blip r:embed=\"{relation}\"/></a:graphicData></a:graphic></wp:{kind}></w:drawing></w:r>";
    }

    internal static byte[] Package(string body, Dictionary<string, byte[]>? extra = null, string? relations = null, string contentTypes = ContentTypes)
    {
        var parts = new Dictionary<string, byte[]>
        {
            ["[Content_Types].xml"] = Encoding.UTF8.GetBytes(contentTypes),
            ["_rels/.rels"] = Encoding.UTF8.GetBytes(RootRels),
            ["word/document.xml"] = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\"?><w:document " + W + "><w:body>" + body + "<w:sectPr/></w:body></w:document>"),
            ["word/styles.xml"] = Encoding.UTF8.GetBytes(Styles),
            ["word/numbering.xml"] = Encoding.UTF8.GetBytes(Numbering),
            ["word/_rels/document.xml.rels"] = Encoding.UTF8.GetBytes(
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" + (relations ?? string.Empty) + "</Relationships>"),
        };
        foreach (var (name, data) in extra ?? [])
        {
            parts[name] = data;
        }

        return Zip(parts.Select(p => (p.Key, p.Value)));
    }

    internal static byte[] Zip(IEnumerable<(string Name, byte[] Data)> parts)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in parts)
            {
                using var stream = zip.CreateEntry(name).Open();
                stream.Write(data);
            }
        }

        return ms.ToArray();
    }

    private static ImportResult Read(string body, Dictionary<string, byte[]>? extra = null, string? relations = null) =>
        DocxReader.Read(Package(body, extra, relations), new StyleSheet { Name = "Mine" });

    private static string Kinds(Document doc) => string.Join(' ', doc.Blocks.Select(b => b.Kind switch
    {
        BlockKind.Heading => "H" + b.Level,
        BlockKind.BulletItem => "ul" + b.Level,
        BlockKind.NumberItem => "ol" + b.Level,
        BlockKind.Image => "img",
        BlockKind.Term => "dt",
        BlockKind.Definition => "dd",
        _ => "p",
    }));

    [Test]
    public static void Real_structure_is_taken_over()
    {
        var result = Read(
            P(R("Bericht"), Style("berschrift1")) +
            P(R("Abschnitt"), Style("Unter")) +
            P(R("Fließtext mit ") + R("fett", "<w:b/>") + R(" und ") + R("kursiv", "<w:i/>") + R(" und ") + R("nicht fett", "<w:b w:val=\"0\"/>") + R(".")) +
            P(R("Punkt"), Style("Liste")) +
            P(R("Unterpunkt"), List(1, 1)) +
            P(R("Schritt"), List(2, 0)) +
            P(R("ohne Liste"), List(0, 0)) +
            P(R("Direkt"), "<w:outlineLvl w:val=\"1\"/>"));
        Assert.Equal("H1 H3 p ul1 ul2 ol1 p H2", Kinds(result.Document));
        Assert.Equal("[Fließtext mit ][fett|b][ und ][kursiv|i][ und nicht fett.]", DocxTests.Dump(result.Document).Split('\n')[3].Split(": ", 2)[1].Trim());
        Assert.False(result.Report.OwnFile);
        Assert.Equal("de-DE", result.Document.Language, "the language of the file's default text");
        Assert.Equal("Mine", result.Document.Styles.Name, "a document from elsewhere gets the default style sheet");
        Assert.Contains("3 headings", string.Join("; ", result.Report.Kept));
        Assert.Equal(0, result.Report.Suggestions.Count);
    }

    [Test]
    public static void Formatting_that_only_looks_like_structure_is_offered_not_applied()
    {
        var result = Read(
            P(R("Einleitung", "<w:b/>")) +
            P(R("Ein normaler Absatz, der mit einem Punkt endet.")) +
            P(R("Größer gesetzt", "<w:sz w:val=\"32\"/>")) +
            P(R("Noch ein Absatz.")) +
            P(R("- erstens")) + P(R("– zweitens")) + P(R("• drittens")) +
            P(R("1. eins")) + P(R("2) zwei")) +
            P(R("Dazwischen.")) +
            P(R("3. Mai war ein Feiertag")) +
            P(R("Fett, aber ein ganzer Satz.", "<w:b/>")) +
            P(R("Ende.")));
        Assert.Equal("p p p p p p p p p p p p p", Kinds(result.Document), "nothing is converted on its own");
        Assert.Equal(3, result.Report.Suggestions.Count);
        var headings = result.Report.Suggestions.Single(s => s.Kind == SuggestionKind.Headings);
        Assert.Equal("0,2", string.Join(',', headings.Blocks), "bold or larger, short, no full stop");
        Assert.Equal("4,5,6", string.Join(',', result.Report.Suggestions.Single(s => s.Kind == SuggestionKind.Bullets).Blocks));
        Assert.Equal("7,8", string.Join(',', result.Report.Suggestions.Single(s => s.Kind == SuggestionKind.Numbers).Blocks), "a lone '3. Mai' is no list");

        foreach (var suggestion in result.Report.Suggestions)
        {
            suggestion.Apply(result.Document);
        }

        Assert.Equal("H1 p H2 p ul1 ul1 ul1 ol1 ol1 p p p p", Kinds(result.Document));
        Assert.Equal("erstens|zweitens|drittens|eins|zwei", string.Join('|', result.Document.Blocks.Skip(4).Take(5).Select(b => b.PlainText)), "the typed markers are gone");
        Assert.False(result.Document.Blocks[0].Inlines[0].Strong, "a heading needs no bold of its own");
    }

    [Test]
    public static void What_the_model_cannot_hold_is_reported()
    {
        string table = "<w:tbl><w:tr><w:tc>" + P(R("A1")) + "</w:tc><w:tc>" + P(R("B1")) + "<w:tbl><w:tr><w:tc>" + P(R("innen")) + "</w:tc></w:tr></w:tbl></w:tc></w:tr>" +
                       "<w:tr><w:tc>" + P(R("A2")) + "</w:tc><w:tc>" + P("") + "</w:tc></w:tr></w:tbl>";
        string textBox = "<w:r><mc:AlternateContent><mc:Choice Requires=\"wps\"><w:drawing><wp:anchor><w:txbxContent>" + P(R("im Kasten")) + "</w:txbxContent></wp:anchor></w:drawing></mc:Choice>" +
                         "<mc:Fallback><w:pict><v:textbox><w:txbxContent>" + P(R("im Kasten")) + "</w:txbxContent></v:textbox></w:pict></mc:Fallback></mc:AlternateContent></w:r>";
        var result = Read(
            P(R("Titelzeile"), Style("Titel")) +
            P("") + P("") +
            table +
            P(R("Zeile eins") + "<w:r><w:br/></w:r>" + R("Zeile zwei") + "<w:r><w:br w:type=\"page\"/></w:r>") +
            P("<w:ins><w:r><w:t>neu </w:t></w:r></w:ins><w:del><w:r><w:delText>alt</w:delText></w:r></w:del>" + R("bleibt")) +
            P(R("Text") + "<w:r><w:footnoteReference w:id=\"2\"/></w:r><w:r><w:commentReference w:id=\"1\"/></w:r>" + R("geheim", "<w:vanish/>")) +
            P(R("Vor dem Kasten") + textBox) +
            P(R("Sehr tief"), List(2, 4)) +
            P(R("Tief"), "<w:outlineLvl w:val=\"7\"/>"),
            relations: "<Relationship Id=\"rId9\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/header\" Target=\"header1.xml\"/>" +
                       "<Relationship Id=\"rId10\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/attachedTemplate\" Target=\"file:///C:/x.dotx\" TargetMode=\"External\"/>",
            extra: new() { ["word/embeddings/oleObject1.bin"] = [1, 2, 3] });

        Assert.Equal("H1 p p p p p p p p ol3 H6", Kinds(result.Document));
        Assert.Equal("A1|B1|innen|A2", string.Join('|', result.Document.Blocks.Skip(1).Take(4).Select(b => b.PlainText)), "cells in reading order, the nested table in its cell");
        Assert.Equal("Zeile eins Zeile zwei", result.Document.Blocks[5].PlainText);
        Assert.Equal("neu bleibt", result.Document.Blocks[6].PlainText, "insertions kept, deletions left out");
        Assert.Equal("Text", result.Document.Blocks[7].PlainText, "no hidden text");
        Assert.Equal("Vor dem Kasten", result.Document.Blocks[8].PlainText);

        string changed = string.Join('\n', result.Report.Changed), dropped = string.Join('\n', result.Report.Dropped);
        Assert.Contains("2 tables with merged cells", changed);
        Assert.Contains("1 paragraph in the Title style became heading 1", changed);
        Assert.Contains("1 line break inside paragraphs became a space", changed);
        Assert.Contains("Tracked changes were taken as accepted", changed);
        Assert.Contains("1 list item deeper than three levels was set to level 3", changed);
        Assert.Contains("1 heading below level 6 was set to level 6", changed);
        Assert.Contains("3 empty paragraphs", dropped);
        Assert.Contains("1 page break", dropped);
        Assert.Contains("1 text box", dropped);
        Assert.Contains("headers and footers", dropped);
        Assert.Contains("1 footnote or endnote", dropped);
        Assert.Contains("1 comment", dropped);
        Assert.Contains("1 stretch of hidden text", dropped);
        Assert.Contains("1 embedded object", dropped);
        Assert.Contains("1 reference to something outside the file", dropped);
        Assert.Contains("Direct formatting", dropped);
        Assert.False(result.Report.IsLossless);
    }

    [Test]
    public static void Links_fields_and_languages_are_read()
    {
        var result = Read(
            P(R("Siehe ") + "<w:hyperlink r:id=\"rId5\" w:tooltip=\"Die Startseite\">" + R("unsere ") + R("Seite", "<w:b/>") + "</w:hyperlink>" + R(" und ") +
              "<w:hyperlink w:anchor=\"_Toc1\">" + R("Kapitel 2") + "</w:hyperlink>" + R(", ") +
              "<w:r><w:fldChar w:fldCharType=\"begin\"/></w:r><w:r><w:instrText xml:space=\"preserve\"> HYPERLINK \"mailto:a@example.org\" </w:instrText></w:r>" +
              "<w:r><w:fldChar w:fldCharType=\"separate\"/></w:r>" + R("Mail") + "<w:r><w:fldChar w:fldCharType=\"end\"/></w:r>" + R(", Stand ") +
              "<w:r><w:fldChar w:fldCharType=\"begin\"/></w:r><w:r><w:instrText> DATE </w:instrText></w:r><w:r><w:fldChar w:fldCharType=\"separate\"/></w:r>" + R("26.11.2026") +
              "<w:r><w:fldChar w:fldCharType=\"end\"/></w:r>" + R(". Das heißt ") + R("accessibility", "<w:lang w:val=\"en-US\"/>") + R(" – ") + R("österreichisch", "<w:lang w:val=\"de-AT\"/>") + R(".")),
            relations: "<Relationship Id=\"rId5\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink\" Target=\"https://example.org/\" TargetMode=\"External\"/>");
        string line = DocxTests.Dump(result.Document).Split('\n')[1];
        Assert.Contains("[unsere |https://example.org/|Die Startseite][Seite|b|https://example.org/|Die Startseite]", line);
        Assert.Contains("[ und Kapitel 2, ]", line, "a jump inside the document is plain text");
        Assert.Contains("[Mail|mailto:a@example.org|]", line);
        Assert.Contains("[, Stand 26.11.2026. Das heißt ]", line, "a field's result is text, its instruction is not");
        Assert.Contains("[accessibility|en-US]", line);
        Assert.Contains("[ – österreichisch.]", line, "a regional variant of the document's language is no mark");
        Assert.Contains("1 link to a place inside the document is plain text now", string.Join('\n', result.Report.Changed));
    }

    [Test]
    public static void Pictures_come_with_their_description_or_without()
    {
        byte[] png = Samples.Png(20, 10, 5, 5, 5);
        const string Image = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/image";
        string relations = $"<Relationship Id=\"rId1\" Type=\"{Image}\" Target=\"media/a.png\"/><Relationship Id=\"rId2\" Type=\"{Image}\" Target=\"media/b.emf\"/>" +
                           $"<Relationship Id=\"rId3\" Type=\"{Image}\" Target=\"https://example.org/c.png\" TargetMode=\"External\"/>";
        string decorative = "<w:r><w:drawing><wp:inline><wp:extent cx=\"360000\" cy=\"180000\"/><wp:docPr id=\"2\" name=\"x\"><a:extLst><a:ext uri=\"{C183D7F6-B498-43B3-948B-1728B52AA6E4}\">" +
                            "<adec:decorative xmlns:adec=\"http://schemas.microsoft.com/office/drawing/2017/decorative\" val=\"1\"/></a:ext></a:extLst></wp:docPr>" +
                            "<a:graphic><a:graphicData><a:blip r:embed=\"rId1\"/></a:graphicData></a:graphic></wp:inline></w:drawing></w:r>";
        var result = Read(
            P(Drawing("rId1", "descr=\"Ein Balken\"")) +
            P(R("Text davor ") + Drawing("rId1", "") + R(" und danach")) +
            P(Drawing("rId1", "descr=\"schwebt\"", floating: true)) +
            P(decorative) +
            P(Drawing("rId2", "descr=\"Vektor\"")) +
            P(Drawing("rId3", "")),
            new() { ["word/media/a.png"] = png, ["word/media/b.emf"] = [1, 0, 0, 0, 9, 9, 9, 9] }, relations);

        Assert.Equal("img p img img img", Kinds(result.Document));
        var images = result.Document.Blocks.Where(b => b.Kind == BlockKind.Image).Select(b => b.Image!).ToList();
        Assert.Equal("Ein Balken", images[0].Alt);
        Assert.Near(50.0, images[0].WidthMm!.Value, 0.001, "the width it had in the file");
        Assert.False(images[1].IsDescribed, "no description in the file: one more thing to fix, not an invented text");
        Assert.Equal("schwebt", images[2].Alt);
        Assert.True(images[3].Decorative);
        Assert.Equal("Text davor  und danach", result.Document.Blocks[1].PlainText);

        string changed = string.Join('\n', result.Report.Changed), dropped = string.Join('\n', result.Report.Dropped);
        Assert.Contains("1 picture stood inside a line of text", changed);
        Assert.Contains("1 picture floated beside the text", changed);
        Assert.Contains("1 picture in a format the app cannot use (emf)", dropped);
        Assert.Contains("1 picture that the file only links to", dropped);

        // With a converter (the app passes Windows' decoders) the vector picture is kept.
        var converted = DocxReader.Read(Package(P(Drawing("rId2", "descr=\"Vektor\"")), new() { ["word/media/b.emf"] = [1, 0, 0, 0] }, relations), new StyleSheet(), _ => png);
        Assert.Equal("img", Kinds(converted.Document));
    }

    [Test]
    public static void Properties_are_read_from_the_file()
    {
        const string Core = "<cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\">" +
                            "<dc:title> Jahresbericht </dc:title><dc:creator>Max</dc:creator><dc:description>Kurz</dc:description><cp:keywords>a, b</cp:keywords><dc:language>en-GB</dc:language></cp:coreProperties>";
        var doc = Read(P(R("x")), new() { ["docProps/core.xml"] = Encoding.UTF8.GetBytes(Core) }).Document;
        Assert.Equal("Jahresbericht|Max|Kurz|a, b|en-GB", $"{doc.Title}|{doc.Author}|{doc.Description}|{doc.Keywords}|{doc.Language}");
    }

    [Test]
    public static void Files_that_are_not_plain_word_documents_are_turned_away()
    {
        static string Why(byte[] file) => Assert.Throws<DocxImportException>(() => DocxReader.Read(file, new StyleSheet())).Message;

        Assert.Contains("empty", Why([]));
        Assert.Contains("old binary Word file", Why([0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0, 0]));
        Assert.Contains("not a .docx file", Why("Just some text, not a package."u8.ToArray()));
        Assert.Contains("damaged", Why([(byte)'P', (byte)'K', 3, 4, 0, 0, 0, 0, 0, 0, 0, 0]));
        Assert.Contains("macros", Why(Package(P(R("x")), contentTypes: ContentTypes.Replace("document.main+xml", "document.macroEnabled.main+xml"))));
        Assert.Contains("macros", Why(Package(P(R("x")), new() { ["word/vbaProject.bin"] = [1, 2, 3] })));
        Assert.Contains("twice", Why(Zip([("[Content_Types].xml", Encoding.UTF8.GetBytes(ContentTypes)), ("word/document.xml", [1]), ("word/Document.xml", [2])])));
        Assert.Contains("leads out of the package", Why(Zip([("[Content_Types].xml", Encoding.UTF8.GetBytes(ContentTypes)), ("../evil.xml", [1])])));
        Assert.Contains("no content-type list", Why(Zip([("word/document.xml", [1])])));
        Assert.Contains("no document part", Why(Zip([("[Content_Types].xml", Encoding.UTF8.GetBytes(ContentTypes)), ("_rels/.rels", Encoding.UTF8.GetBytes(RootRels))])));

        // A document type definition is where entity attacks start; a part that has one is not read.
        byte[] bomb = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><!DOCTYPE d [<!ENTITY a \"aaaaaaaaaa\"><!ENTITY b \"&a;&a;&a;&a;&a;&a;&a;&a;\">]>" +
                                             "<w:document " + W + "><w:body><w:p><w:r><w:t>&b;</w:t></w:r></w:p></w:body></w:document>");
        Assert.Contains("document type definition", Why(Package(P(R("x")), new() { ["word/document.xml"] = bomb })));
    }

    [Test]
    public static void The_original_is_never_touched()
    {
        byte[] file = Package(P(R("Bleibt"), Style("berschrift1")));
        byte[] copy = [.. file];
        var doc = DocxReader.Read(file, new StyleSheet()).Document;
        doc.Blocks[0].Inlines[0].Text = "Geändert";
        Assert.True(file.AsSpan().SequenceEqual(copy), "reading and editing leave the file's bytes as they were");
    }

    [Test]
    public static void A_file_saved_again_by_word_keeps_this_apps_mark()
    {
        // Word rewrites every part but keeps custom properties and style names: the file is still read as the app's own.
        byte[] own = DocxWriter.Write(Samples.Full(), Samples.Date);
        var parts = DocxTests.Parts(own).ToDictionary(p => p.Key, p => Encoding.UTF8.GetBytes(p.Value.Replace("AccessibleDocWriter</Application>", "Microsoft Office Word</Application>")));
        using (var zip = new ZipArchive(new MemoryStream(own)))
        {
            foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith("word/media/", StringComparison.Ordinal)))
            {
                using var ms = new MemoryStream();
                entry.Open().CopyTo(ms);
                parts[entry.FullName] = ms.ToArray();
            }
        }

        var result = DocxReader.Read(Zip(parts.Select(p => (p.Key, p.Value))), new StyleSheet());
        Assert.True(result.Report.OwnFile);
        Assert.Equal(DocxTests.Dump(Samples.Full()).Split('\n')[0], DocxTests.Dump(result.Document).Split('\n')[0]);
    }
}
