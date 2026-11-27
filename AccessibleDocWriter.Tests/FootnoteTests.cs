using System.Text;
using System.Text.RegularExpressions;
using AccessibleDocWriter.Core.Checks;
using AccessibleDocWriter.Core.Docx;
using AccessibleDocWriter.Core.Export;
using AccessibleDocWriter.Core.Layout;
using AccessibleDocWriter.Core.Model;

namespace AccessibleDocWriter.Tests;

/// <summary>Footnotes: in the model, on the page, in the PDF's structure and in the .docx.</summary>
public static class FootnoteTests
{
    private static Document Doc(params Block[] blocks)
    {
        var doc = new Document { Title = "Fußnoten", Language = "de-DE" };
        doc.Styles.Font = Samples.Family;
        doc.Blocks.AddRange(blocks);
        return doc;
    }

    /// <summary>"Das Logo liegt als SVG¹ vor und im PDF² auch." with a note that has every look a note can have.</summary>
    private static Block Noted()
    {
        var block = new Block { Kind = BlockKind.Paragraph };
        block.Inlines.Add(new Inline("Das Logo liegt als SVG"));
        block.Inlines.Add(Inline.Footnote(
            new Inline("SVG steht für "), new Inline("Scalable Vector Graphics") { Language = "en", Emphasis = true },
            new Inline(", siehe "), new Inline("W3C") { Link = "https://www.w3.org/Graphics/SVG/", Strong = true }, new Inline(".")));
        block.Inlines.Add(new Inline(" vor und im PDF"));
        block.Inlines.Add(Inline.Footnote(new Inline("Portable Document Format") { Language = "en" }));
        block.Inlines.Add(new Inline(" auch."));
        return block;
    }

    private static string Text(PageLayout page, Func<TextItem, bool> which) =>
        string.Concat(page.Items.OfType<TextItem>().Where(which).SelectMany(t => t.Texts));

    // ── Model ────────────────────────────────────────────────────────────────

    [Test]
    public static void A_footnote_stands_in_the_text_without_being_text()
    {
        var block = Noted();
        Assert.Equal("Das Logo liegt als SVG vor und im PDF auch.", block.PlainText);
        Assert.Equal(2, block.Notes.Count());
        Assert.Equal("SVG steht für Scalable Vector Graphics, siehe W3C.", block.Notes.First().NoteText);

        // Tidying joins runs of one look, but never across a footnote, and never drops one.
        var runs = new Block { Kind = BlockKind.Paragraph };
        runs.Inlines.AddRange([new Inline("a"), new Inline("b"), Inline.Footnote(new Inline("x"), new Inline("y"), Inline.Footnote(new Inline("inner"))), new Inline("c"), new Inline(string.Empty)]);
        runs.Tidy();
        Assert.Equal(3, runs.Inlines.Count);
        Assert.Equal("ab", runs.Inlines[0].Text);
        Assert.True(runs.Inlines[1].IsNote && runs.Inlines[1].Note!.Count == 1 && runs.Inlines[1].NoteText == "xy", "a note's own runs are joined, and a note holds no note");

        // A block that is nothing but a footnote is not empty; a copy has its own note text.
        var only = new Block { Kind = BlockKind.Paragraph, Inlines = [Inline.Footnote(new Inline("Nur eine Anmerkung"))] };
        Assert.False(only.IsEmpty);
        var copy = only.Inlines[0].Clone();
        copy.Note![0].Text = "anders";
        Assert.Equal("Nur eine Anmerkung", only.Inlines[0].NoteText);
    }

    [Test]
    public static void A_footnote_counts_as_a_change_and_is_checked()
    {
        var a = Doc(new Block(BlockKind.Heading, "Titel"), Noted());
        var b = Doc(new Block(BlockKind.Heading, "Titel"), Noted());
        Assert.Equal(DocumentSignature.Of(a), DocumentSignature.Of(b));
        b.Blocks[1].Inlines[1].Note![0].Text = "SVG heißt ";
        Assert.True(DocumentSignature.Of(a) != DocumentSignature.Of(b), "a changed note is a changed document");

        var bad = Doc(new Block(BlockKind.Heading, "Titel"), new Block
        {
            Kind = BlockKind.Paragraph,
            Inlines = [new Inline("Text"), Inline.Footnote(new Inline("  ")), Inline.Footnote(new Inline("hier") { Link = "kein link" }, new Inline("x") { Language = "nicht gültig!" })],
        });
        var issues = DocumentChecks.Run(bad).Where(i => i.Level == IssueLevel.Fix).Select(i => i.Message).ToList();
        Assert.True(issues.Any(m => m.Contains("footnote is empty", StringComparison.Ordinal)), "an empty note is to be fixed");
        Assert.True(issues.Any(m => m.Contains("no valid address", StringComparison.Ordinal)), "a note's link is checked");
        Assert.True(issues.Any(m => m.Contains("not a valid language tag", StringComparison.Ordinal)), "a note's language mark is checked");
    }

    // ── Page ─────────────────────────────────────────────────────────────────

    [Test]
    public static void Notes_stand_at_the_bottom_of_their_page_under_a_line()
    {
        var layout = LayoutEngine.Run(Doc(new Block(BlockKind.Heading, "Titel"), Noted(), new Block(BlockKind.Paragraph, "Danach.")), Samples.Fonts);
        var page = layout.Pages.Single();
        Assert.Equal("TitelDas Logo liegt als SVG1 vor und im PDF2 auch.Danach.", Text(page, t => t.Node is not null && !t.InNote));
        Assert.Equal("1 SVG steht für Scalable Vector Graphics, siehe W3C.2 Portable Document Format", Text(page, t => t.InNote));

        var body = page.Items.OfType<TextItem>().Where(t => t.Node is not null && !t.InNote).ToList();
        var notes = page.Items.OfType<TextItem>().Where(t => t.InNote).ToList();
        var rule = page.Items.OfType<RuleItem>().Single();
        double bottom = layout.PageHeight - (25 * 72 / 25.4); // the style sheet's bottom margin
        Assert.True(rule.Artifact is not null, "the line is drawn, not read");
        Assert.True(rule.Y > body.Max(t => t.Bottom) && rule.Y + rule.Thickness < notes.Min(t => t.Top), "the line lies between the text and the notes");
        Assert.Near(bottom, notes.Max(t => t.Bottom), 0.6, "the last note ends where the text area ends");

        // The number in the text is small and raised; the one before the note too.
        var mark = body.First(t => t.Jump is not null);
        Assert.Equal("Fußnote 1", mark.LinkDescription, "what the number is, for someone who hears it");
        Assert.True(mark.Jump!.Place is { Page: 0 } place && Math.Abs(place.Top - notes.Min(t => t.Top)) < 0.01, "the number knows where its note stands");
        var word = body.First(t => string.Concat(t.Texts).StartsWith("Das Logo", StringComparison.Ordinal));
        Assert.True(mark.Size < word.Size * 0.7 && mark.Rise > 0 && mark.Baseline < word.Baseline, "raised and small");
        Assert.Near(word.X + word.Width, mark.X, 0.01, "right after the word");

    }

    [Test]
    public static void A_block_and_its_notes_go_to_the_next_page_together()
    {
        string filler = "Eine Zeile Text, die den Absatz füllt und füllt. ";
        string long_note = string.Concat(Enumerable.Repeat("Eine lange Anmerkung, die Platz braucht. ", 24));
        for (int count = 14; count <= 26; count++)
        {
            var blocks = Enumerable.Range(1, count).Select(i => new Block(BlockKind.Paragraph, "Absatz " + i + ". " + string.Concat(Enumerable.Repeat(filler, 5)))).ToList();
            var noted = new Block(BlockKind.Paragraph, "Der Absatz mit der Anmerkung");
            noted.Inlines.Add(Inline.Footnote(new Inline(long_note)));
            blocks.Add(noted);
            blocks.Add(new Block(BlockKind.Paragraph, "Schluss."));
            var layout = LayoutEngine.Run(Doc([.. blocks]), Samples.Fonts);
            double edge = 0;
            for (int p = 0; p < layout.Pages.Count; p++)
            {
                var page = layout.Pages[p];
                var body = page.Items.OfType<TextItem>().Where(t => t.Node is not null && !t.InNote).ToList();
                var notes = page.Items.OfType<TextItem>().Where(t => t.InNote).ToList();
                bool hasReference = body.Any(t => t.Node!.Type == "Link" && t.Node.Parent!.Type == "Reference");
                Assert.Equal(hasReference, notes.Count > 0, $"with {count} paragraphs, page {p + 1}: a note is on the page of its number");
                if (notes.Count > 0)
                {
                    edge = Math.Max(edge, 1);
                    Assert.True(body.Max(t => t.Bottom) < page.Items.OfType<RuleItem>().Single().Y, $"with {count} paragraphs: the text ends above the notes");
                }
            }

            Assert.True(edge > 0, "the note is somewhere");
        }
    }

    // ── PDF ──────────────────────────────────────────────────────────────────

    [Test]
    public static void The_pdf_tags_number_and_note_and_names_the_note()
    {
        var doc = Doc(new Block(BlockKind.Heading, "Titel"), Noted());
        var (bytes, _) = PdfExport.Build(doc, Samples.Fonts, Samples.Producer, Samples.Date);
        string pdf = Encoding.Latin1.GetString(bytes);
        Assert.Equal(2, Regex.Matches(pdf, "/S /Reference").Count);
        Assert.Equal(2, Regex.Matches(pdf, "/S /Note").Count);
        Assert.Equal(2, Regex.Matches(pdf, "/S /Lbl").Count, "each note begins with its number as a label");

        // Every note has an identifier of its own (PDF/UA-1, 7.9), and the tree's root lists them in order.
        var ids = Regex.Matches(pdf, @"/S /Note (?:(?!endobj).)*?/ID \(([^)]+)\)", RegexOptions.Singleline).Select(m => m.Groups[1].Value).ToList();
        Assert.Equal("fn1,fn2", string.Join(',', ids));
        var tree = Regex.Match(pdf, @"/IDTree << /Names \[\(fn1\) (\d+) 0 R \(fn2\) (\d+) 0 R\] >>");
        Assert.True(tree.Success, "the identifiers are listed at the structure's root");

        // A note is no part of the paragraph that refers to it: it is the paragraph's neighbour, and follows it at once.
        var parent = Regex.Match(pdf, @"(\d+) 0 obj\s*<< /Type /StructElem /S /P /P (\d+) 0 R");
        int paragraph = int.Parse(parent.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        int document = int.Parse(parent.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(2, Regex.Matches(pdf, $"/S /Note /P {document} 0 R").Count);
        int note = int.Parse(tree.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), second = int.Parse(tree.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(Regex.IsMatch(pdf, $@"{document} 0 obj\s*<< /Type /StructElem /S /Document (?:(?!endobj).)*?/K \[\d+ 0 R {paragraph} 0 R {note} 0 R {second} 0 R\]", RegexOptions.Singleline),
            "heading, paragraph, then its two notes");

        // Beside its paragraph a note is a block, and says so; inside a list item's body it stays inline.
        Assert.Equal(2, Regex.Matches(pdf, @"/S /Note (?:(?!endobj).)*?/A << /O /Layout /Placement /Block >>", RegexOptions.Singleline).Count);
        var item = new Block(BlockKind.BulletItem, "Punkt");
        item.Inlines.Add(Inline.Footnote(new Inline("Zum Punkt")));
        string list = Encoding.Latin1.GetString(PdfExport.Build(Doc(new Block(BlockKind.Heading, "Titel"), item), Samples.Fonts, Samples.Producer, Samples.Date).Pdf);
        Assert.True(Regex.IsMatch(list, @"/S /Note ") && !list.Contains("/Placement /Block", StringComparison.Ordinal), "a note in a list item is not a block");

        // The number in the text is a link inside a reference, and leads to the note on the page.
        var reference = Regex.Match(pdf, $@"(\d+) 0 obj\s*<< /Type /StructElem /S /Reference /P {paragraph} 0 R");
        Assert.True(reference.Success, "the reference is in the paragraph");
        Assert.Equal(2, Regex.Matches(pdf, @"/S /Link /P \d+ 0 R(?:(?!endobj).)*?/Type /OBJR", RegexOptions.Singleline).Count - 1, "two numbers and the note's own link are link elements with their annotation");
        Assert.Equal(2, Regex.Matches(pdf, @"/Subtype /Link (?:(?!endobj).)*?/Contents [^/]*/Dest \[\d+ 0 R /XYZ ", RegexOptions.Singleline).Count, "each number jumps to a place in the file");
        Assert.True(Regex.IsMatch(pdf, $"/S /Link /P {note} 0 R"), "a link in a note is a link");
        Assert.True(Regex.IsMatch(pdf, $@"/S /Span /P {note} 0 R(?:(?!endobj).)*?/Lang \(en\)", RegexOptions.Singleline), "a language mark in a note is a span with its language");
        Assert.Lacks("/IDTree", Encoding.Latin1.GetString(PdfExport.Build(Samples.Full(), Samples.Fonts, Samples.Producer, Samples.Date).Pdf), "a document without notes has no identifier tree");
    }

    // ── .docx ────────────────────────────────────────────────────────────────

    [Test]
    public static void The_docx_holds_real_footnotes_and_gives_them_back()
    {
        var doc = Doc(new Block(BlockKind.Heading, "Titel"), Noted());
        byte[] file = DocxWriter.Write(doc, Samples.Date);
        var parts = DocxTests.Parts(file);
        Assert.Equal(2, Regex.Matches(parts["word/document.xml"], "<w:footnoteReference ").Count);
        string notes = parts["word/footnotes.xml"];
        Assert.Contains("w:type=\"separator\" w:id=\"-1\"", notes);
        Assert.Contains("w:type=\"continuationSeparator\" w:id=\"0\"", notes);
        Assert.Equal(2, Regex.Matches(notes, "<w:footnoteRef ?/>").Count);
        Assert.Contains("<w:pStyle w:val=\"FootnoteText\"", notes);
        Assert.Contains("w:hyperlink", notes);
        Assert.Contains("https://www.w3.org/Graphics/SVG/", parts["word/_rels/footnotes.xml.rels"], "a note's link is named in the note part's own relationships");
        Assert.Lacks("w3.org", parts["word/_rels/document.xml.rels"]);
        Assert.Contains("footnotes+xml", parts["[Content_Types].xml"]);
        Assert.Contains("relationships/footnotes", parts["word/_rels/document.xml.rels"]);
        Assert.Contains("<w:footnotePr>", parts["word/settings.xml"]);
        Assert.Contains("w:styleId=\"FootnoteReference\"", parts["word/styles.xml"]);

        var back = DocxReader.Read(file, new StyleSheet()).Document;
        Assert.Equal(DocxTests.Dump(doc), DocxTests.Dump(back));
        var read = back.Blocks[1].Notes.ToList();
        Assert.Equal(2, read.Count);
        Assert.Equal("SVG steht für |Scalable Vector Graphics|, siehe |W3C|.", string.Join('|', read[0].Note!.Select(n => n.Text)));
        Assert.True(read[0].Note![1] is { Language: "en", Emphasis: true }, "language and emphasis come back");
        Assert.True(read[0].Note![3] is { Link: "https://www.w3.org/Graphics/SVG/", Strong: true }, "link and strong come back");
        Assert.Equal(DocumentSignature.Of(doc), DocumentSignature.Of(back));

        // A document without footnotes has no footnote part.
        var plain = DocxTests.Parts(DocxWriter.Write(Samples.Full(), Samples.Date));
        Assert.False(plain.ContainsKey("word/footnotes.xml"));
        Assert.Lacks("footnotePr", plain["word/settings.xml"]);
    }

    [Test]
    public static void The_footnote_style_travels_with_the_file()
    {
        var doc = Doc(new Block(BlockKind.Heading, "Titel"), Noted());
        doc.Styles.Footnote.Size = 7.5;
        doc.Styles.Footnote.Italic = true;
        var back = DocxReader.Read(DocxWriter.Write(doc, Samples.Date), new StyleSheet()).Document.Styles;
        Assert.Near(7.5, back.Footnote.Size);
        Assert.True(back.Footnote.Italic);

        // Settings written before there were footnotes get the style on loading.
        var old = StyleSheet.FromJson(new StyleSheet().ToJson().Replace("\"Footnote\"", "\"Gone\"", StringComparison.Ordinal));
        Assert.NotNull(old);
        Assert.Near(9, old!.Footnote.Size);
        Assert.True(new StyleSheet().Entries().Any(e => e.Name == "Footnote"), "the style can be set up like the others");
    }

    [Test]
    public static void Foreign_footnotes_and_endnotes_are_kept()
    {
        const string w = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"";
        string body =
            "<w:p><w:r><w:t>Wort</w:t></w:r><w:r><w:footnoteReference w:id=\"2\"/></w:r><w:r><w:t xml:space=\"preserve\"> und Ende</w:t></w:r>" +
            "<w:r><w:endnoteReference w:id=\"1\"/></w:r><w:r><w:footnoteReference w:id=\"9\"/></w:r></w:p>";
        string footnotes = $"<w:footnotes {w}><w:footnote w:type=\"separator\" w:id=\"-1\"><w:p><w:r><w:separator/></w:r></w:p></w:footnote>" +
            "<w:footnote w:id=\"2\"><w:p><w:r><w:footnoteRef/></w:r><w:r><w:t xml:space=\"preserve\"> Erste Zeile</w:t></w:r></w:p>" +
            "<w:p><w:r><w:rPr><w:b/></w:rPr><w:t>zweite</w:t></w:r><w:hyperlink r:id=\"rLink\"><w:r><w:t>Seite</w:t></w:r></w:hyperlink>" +
            "<w:r><w:footnoteReference w:id=\"2\"/></w:r></w:p></w:footnote></w:footnotes>";
        string endnotes = $"<w:endnotes {w}><w:endnote w:id=\"1\"><w:p><w:r><w:endnoteRef/></w:r><w:r><w:t>Am Schluss</w:t></w:r></w:p></w:endnote></w:endnotes>";
        var file = SalvageTests.Package(body,
            new Dictionary<string, byte[]>
            {
                ["word/footnotes.xml"] = Encoding.UTF8.GetBytes(footnotes),
                ["word/endnotes.xml"] = Encoding.UTF8.GetBytes(endnotes),
                ["word/_rels/footnotes.xml.rels"] = Encoding.UTF8.GetBytes(
                    "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rLink\" " +
                    "Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink\" Target=\"https://example.org/\" TargetMode=\"External\"/></Relationships>"),
            },
            "<Relationship Id=\"rF\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/footnotes\" Target=\"footnotes.xml\"/>" +
            "<Relationship Id=\"rE\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/endnotes\" Target=\"endnotes.xml\"/>");
        var result = DocxReader.Read(file, new StyleSheet());
        var block = result.Document.Blocks.Single();
        Assert.Equal("Wort und Ende", block.PlainText);
        var notes = block.Notes.ToList();
        Assert.Equal(2, notes.Count);
        Assert.Equal("Erste Zeile zweiteSeite", notes[0].NoteText, "a note of two paragraphs is one, with a space between; a note in a note is left out");
        Assert.True(notes[0].Note!.Any(n => n is { Text: "zweite", Strong: true }), "strong is kept");
        Assert.True(notes[0].Note!.Any(n => n is { Text: "Seite", Link: "https://example.org/" }), "the note's link is found in the note part's relationships");
        Assert.Equal("Am Schluss", notes[1].NoteText);
        Assert.True(block.Inlines[1].IsNote && block.Inlines[^1].IsNote, "the notes stand where their numbers stood");
        Assert.True(result.Report.Kept.Any(k => k.StartsWith("2 footnotes", StringComparison.Ordinal)), string.Join("; ", result.Report.Kept));
        Assert.True(result.Report.Changed.Any(c => c.Contains("1 endnote became a footnote", StringComparison.Ordinal)), string.Join("; ", result.Report.Changed));
        Assert.True(result.Report.Dropped.Any(d => d.StartsWith("2 footnotes or endnotes", StringComparison.Ordinal)), "a reference to a note that is not there, and one inside a note, are said to be dropped");
    }
}
