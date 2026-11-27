using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using AccessibleDocWriter.Core.Checks;
using AccessibleDocWriter.Core.Docx;
using AccessibleDocWriter.Core.Export;
using AccessibleDocWriter.Core.Layout;
using AccessibleDocWriter.Core.Model;

namespace AccessibleDocWriter.Tests;

/// <summary>Simple tables: in the model, on the page, in the PDF's structure and in the .docx.</summary>
public static class TableTests
{
    private static Document Doc(params Block[] blocks)
    {
        var doc = new Document { Title = "Ergebnisse", Language = "de-DE" };
        doc.Styles.Font = Samples.Family;
        doc.Blocks.AddRange(blocks);
        return doc;
    }

    /// <summary>The results of a round: team names wide, numbers narrow and set right.</summary>
    private static Block Round(TableWidth width = TableWidth.FitFull, bool headerColumn = true, string caption = "Ergebnisse der 1. Runde")
    {
        var table = DocTable.Of(
            ["Mannschaft", "Spiele", "Tore", "Punkte"],
            ["FC Hinterhof Nord", "3", "7:2", "9"],
            ["Sportfreunde Kleingarten", "3", "4:4", "4"],
            ["SV Feierabend", "3", "1:6", "0"]);
        table.Caption = caption;
        table.HeaderColumn = headerColumn;
        table.Width = width;
        table.Columns[1] = CellAlign.Center;
        table.Columns[2] = CellAlign.Right;
        table.Columns[3] = CellAlign.Right;
        return new Block { Kind = BlockKind.Table, Table = table };
    }

    private static string Entry(byte[] docx, string name)
    {
        using var zip = new ZipArchive(new MemoryStream(docx), ZipArchiveMode.Read);
        using var reader = new StreamReader(zip.GetEntry(name)!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    // ── Model ────────────────────────────────────────────────────────────────

    [Test]
    public static void A_table_is_made_regular()
    {
        var table = new DocTable { Rows = [[[new Inline(" a ")], [new Inline("b")]], [[new Inline("c"), new Inline("d"), Inline.Footnote(new Inline("no"))]]] };
        table.Rows[0].AddRange(Enumerable.Range(0, 12).Select(i => new List<Inline> { new("x") }));
        table.Tidy();
        Assert.Equal(DocTable.MostColumns, table.ColumnCount, "at most ten columns");
        Assert.True(table.Rows.All(r => r.Count == 10), "every row has as many cells");
        Assert.Equal("a", DocTable.TextOf(table.Rows[0][0]), "a cell's text is trimmed");
        Assert.Equal(1, table.Rows[1][0].Count, "runs of one look are joined, and a cell holds no footnote");
        Assert.Equal("cd", table.Rows[1][0][0].Text);

        var block = Round();
        Assert.False(block.IsEmpty);
        Assert.True(new Block { Kind = BlockKind.Table }.IsEmpty, "a table block without a table is nothing");
        Assert.True(block.Table!.IsHeader(0, 2) && block.Table.IsHeader(2, 0) && !block.Table.IsHeader(2, 2));

        // A table is part of what the document says: a changed cell, alignment or caption is a changed document.
        var a = Doc(Round());
        Assert.Equal(DocumentSignature.Of(a), DocumentSignature.Of(Doc(Round())));
        foreach (Action<DocTable> change in new Action<DocTable>[]
                 {
                     t => t.Rows[1][3][0].Text = "8", t => t.Columns[1] = CellAlign.Left, t => t.Caption = "Runde 2", t => t.HeaderColumn = false, t => t.Width = TableWidth.Even,
                 })
        {
            var b = Doc(Round());
            change(b.Blocks[0].Table!);
            Assert.True(DocumentSignature.Of(a) != DocumentSignature.Of(b), "a changed table is a changed document");
        }

        var copy = block.Table.Clone();
        copy.Rows[1][0][0].Text = "anders";
        Assert.Equal("FC Hinterhof Nord", DocTable.TextOf(block.Table.Rows[1][0]), "a copy has its own cells");
    }

    [Test]
    public static void Column_widths_follow_the_mode()
    {
        double[] natural = [120, 30, 30, 20];
        var even = LayoutEngine.ColumnWidths(TableWidth.Even, natural, 400);
        Assert.True(even.All(w => Math.Abs(w - 100) < 1e-9), "even: all the same");

        var full = LayoutEngine.ColumnWidths(TableWidth.FitFull, natural, 400);
        Assert.Near(400, full.Sum(), 1e-6, "full width");
        Assert.Near(170, full[0], 1e-6, "what is left over is shared out evenly");
        Assert.Near(70, full[3], 1e-6);

        var own = LayoutEngine.ColumnWidths(TableWidth.FitOwn, natural, 400);
        Assert.Near(200, own.Sum(), 1e-6, "own width: no wider than needed");

        // Too wide: the narrow columns keep their width, the widest give way.
        foreach (var mode in new[] { TableWidth.FitFull, TableWidth.FitOwn })
        {
            var tight = LayoutEngine.ColumnWidths(mode, [300, 200, 30, 20], 350);
            Assert.Near(350, tight.Sum(), 1e-6, "never wider than the text");
            Assert.Near(30, tight[2], 1e-6);
            Assert.Near(20, tight[3], 1e-6);
            Assert.Near(150, tight[0], 1e-6, "the two wide ones share what is left");
            Assert.Near(150, tight[1], 1e-6);
        }
    }

    // ── Checks ───────────────────────────────────────────────────────────────

    [Test]
    public static void Checks_ask_for_named_headers_readable_colours_and_a_caption()
    {
        List<Issue> Run(Document doc) => DocumentChecks.Run(doc).ToList();
        var good = Doc(new Block(BlockKind.Heading, "Titel"), Round());
        Assert.Empty(Run(good).Where(i => i.Message.Contains("table", StringComparison.OrdinalIgnoreCase)).Select(i => i.Message), "a complete table");

        // The corner of header row and header column may be empty; any other header cell may not.
        var corner = Doc(new Block(BlockKind.Heading, "Titel"), Round());
        corner.Blocks[1].Table!.Rows[0][0].Clear();
        Assert.Empty(Run(corner).Where(i => i.Level == IssueLevel.Fix).Select(i => i.Message), "the corner may be empty");
        corner.Blocks[1].Table!.Rows[0][2].Clear();
        corner.Blocks[1].Table!.Rows[2][0].Clear();
        var unnamed = Run(corner).Single(i => i.Level == IssueLevel.Fix);
        Assert.Contains("2 header cells", unnamed.Message);
        Assert.Equal(1, unnamed.Block);

        var plain = Doc(new Block(BlockKind.Heading, "Titel"), Round(caption: string.Empty));
        Assert.True(Run(plain).Any(i => i.Level == IssueLevel.Hint && i.Message.Contains("no caption", StringComparison.Ordinal)), "a hint for a missing caption");
        var list = Doc(new Block(BlockKind.Heading, "Titel"), new Block { Kind = BlockKind.Table, Table = DocTable.Of(["Eins"], ["Zwei"]) });
        Assert.True(Run(list).Any(i => i.Level == IssueLevel.Hint && i.Message.Contains("list", StringComparison.Ordinal)), "one column is a list");

        // Text has to stand out from the colour behind its cell.
        var dark = Doc(new Block(BlockKind.Heading, "Titel"), Round());
        dark.Styles.TableHeaderBackground = "#333333";
        Assert.True(Run(dark).Any(i => i.Level == IssueLevel.Fix && i.Message.Contains("Table header", StringComparison.Ordinal) && i.Message.Contains("header cells", StringComparison.Ordinal)));
        dark.Styles.TableHeader.Color = "#FFFFFF";
        Assert.Empty(Run(dark).Where(i => i.Level == IssueLevel.Fix).Select(i => i.Message), "white on dark is fine, though it would not be on white");
        dark.Styles.TableCellBackground = "#1A4FA0";
        Assert.True(Run(dark).Count(i => i.Level == IssueLevel.Fix && i.Message.Contains("a table's cells", StringComparison.Ordinal)) == 2, "the cell text and the link colour both");
        dark.Blocks.RemoveAt(1);
        Assert.Empty(Run(dark).Where(i => i.Message.Contains("table", StringComparison.Ordinal)).Select(i => i.Message), "without a table its colours do not matter");
    }

    // ── Pages ────────────────────────────────────────────────────────────────

    private static List<TextItem> Texts(PageLayout page) => page.Items.OfType<TextItem>().Where(t => t.Artifact is null && (t.Node is not null || t.Glyphs.Count > 0)).ToList();

    private static TextItem Cell(PageLayout page, string text) => page.Items.OfType<TextItem>().First(t => string.Concat(t.Texts).Trim() == text);

    [Test]
    public static void Columns_line_up_and_numbers_stand_right()
    {
        var layout = LayoutEngine.Run(Doc(new Block(BlockKind.Heading, "Titel"), Round(), new Block(BlockKind.Paragraph, "Danach.")), Samples.Fonts);
        var page = layout.Pages[0];
        double[] widths = layout.TableColumns[1];
        Assert.Equal(4, widths.Length);
        double left = 0;
        foreach (var item in page.Items.OfType<TextItem>().Where(t => t.Node?.Type == "H1"))
        {
            left = item.X;
        }

        Assert.Near(layout.PageWidth - 2 * left, widths.Sum(), 0.5, "full width");
        Assert.True(widths[0] > widths[1] && widths[0] > widths[3], "the names get the room, the numbers little");

        // Left column: every cell starts at the same place. Right columns: every cell ends at the same place.
        var names = new[] { "Mannschaft", "FC Hinterhof Nord", "Sportfreunde Kleingarten", "SV Feierabend" }.Select(t => Cell(page, t)).ToList();
        Assert.True(names.All(n => Math.Abs(n.X - names[0].X) < 0.01), "names start together");
        var points = new[] { "Punkte", "9", "4", "0" }.Select(t => Cell(page, t)).ToList();
        Assert.True(points.All(p => Math.Abs(p.X + p.Width - (points[0].X + points[0].Width)) < 0.01), "points end together");
        var games = Cell(page, "Spiele");
        double start = left + widths[0], middle = start + widths[1] / 2;
        Assert.Near(middle, games.X + games.Width / 2, 0.01, "centred");

        // Rows follow each other, the caption above; the paragraph after stands below the last row.
        var caption = page.Items.OfType<TextItem>().First(t => t.Node?.Type == "Caption");
        Assert.True(caption.Baseline < names[0].Baseline && names[0].Baseline < names[1].Baseline && names[1].Baseline < names[2].Baseline);
        Assert.True(Cell(page, "Danach.").Top > names[3].Bottom, "the text goes on below the table");
        Assert.Near(names[1].Baseline, points[1].Baseline, 0.01, "a row's cells share a baseline");

        // Behind the header cells is their colour, under each row a line; neither is content.
        var boxes = page.Items.OfType<BoxItem>().ToList();
        Assert.True(boxes.Count(b => b.Color.Equals(Rgb.Parse("#E3EAF2", Rgb.White))) == 7, "four header cells in the row, three in the column");
        Assert.Equal(4, boxes.Count(b => b.Height <= 1.01 && Math.Abs(b.Width - widths.Sum()) < 0.01));
        Assert.True(boxes.All(b => b.Node is null));

        // Own width: no wider than its cells need. Even: four equal columns.
        var own = LayoutEngine.Run(Doc(Round(TableWidth.FitOwn)), Samples.Fonts).TableColumns[0];
        Assert.True(own.Sum() < widths.Sum() - 50, "own width is narrower");
        var even = LayoutEngine.Run(Doc(Round(TableWidth.Even)), Samples.Fonts).TableColumns[0];
        Assert.True(even.All(w => Math.Abs(w - even[0]) < 0.01));
    }

    [Test]
    public static void A_cell_wraps_and_the_row_grows()
    {
        var block = Round();
        block.Table!.Rows[2][0] = [new Inline(string.Join(' ', Enumerable.Repeat("Sportfreunde Kleingarten am Bahndamm", 6)))];
        var layout = LayoutEngine.Run(Doc(block), Samples.Fonts);
        var page = layout.Pages[0];
        var lines = page.Items.OfType<TextItem>().Where(t => t.Node?.Type == "TH" && string.Concat(t.Texts).Contains("Bahndamm", StringComparison.Ordinal)).ToList();
        Assert.True(lines.Count > 1, "the long name wraps");
        double edge = lines[0].X - 4 + layout.TableColumns[0][0];
        Assert.True(lines.All(l => l.X + l.Width <= edge + 0.01), "and stays in its column");
        Assert.True(Cell(page, "SV Feierabend").Top > lines[^1].Baseline, "the next row starts below the tall one");
        Assert.Near(layout.PageWidth, layout.TableColumns[0].Sum() + 2 * (lines[0].X - 4), 0.5, "the table is as wide as the text and no wider");
    }

    [Test]
    public static void A_table_stays_whole_or_breaks_between_rows_with_its_header_again()
    {
        // Fits on a page, but not on what is left of this one: it goes to the next page whole, its caption with it.
        var filler = Enumerable.Range(0, 27).Select(i => new Block(BlockKind.Paragraph, "Zeile " + i)).ToList();
        var layout = LayoutEngine.Run(Doc([new Block(BlockKind.Heading, "Titel"), .. filler, Round()]), Samples.Fonts);
        Assert.Equal(2, layout.Pages.Count);
        Assert.False(layout.Pages[0].Items.OfType<TextItem>().Any(t => t.Node?.Type is "Caption" or "TH" or "TD"), "nothing of the table on the first page");
        Assert.Equal(new PageStart(1, 28, 0), layout.PageStarts.Single(), "the second page starts with the table");
        Assert.True(layout.Pages[0].Items.OfType<TextItem>().Any(t => string.Concat(t.Texts) == "Zeile 26"), "all the text before it is on the first");

        // Taller than a page: it breaks between rows, and the header row is drawn again, as decoration.
        var rows = new List<string[]> { new[] { "Nr.", "Name" } };
        rows.AddRange(Enumerable.Range(1, 80).Select(i => new[] { i.ToString(System.Globalization.CultureInfo.InvariantCulture), "Spieler " + i }));
        var tall = new Block { Kind = BlockKind.Table, Table = DocTable.Of([.. rows]) };
        var broken = LayoutEngine.Run(Doc(tall), Samples.Fonts);
        Assert.True(broken.Pages.Count >= 2, "the table runs over");
        var second = broken.Pages[1];
        var repeated = second.Items.OfType<TextItem>().Where(t => t.Node is null && t.Artifact is null && string.Concat(t.Texts) is "Nr." or "Name").ToList();
        Assert.Equal(2, repeated.Count, "the header row again");
        Assert.True(repeated.All(r => second.Items.OfType<TextItem>().Where(t => t.Node?.Type == "TD").All(d => d.Baseline > r.Baseline)), "above the page's rows");
        Assert.Equal(1, broken.Pages.SelectMany(p => p.Items.OfType<TextItem>()).Count(t => t.Node?.Type == "TH" && string.Concat(t.Texts) == "Name"), "and read once only");
        var startOfSecond = broken.PageStarts.First();
        Assert.Equal(0, startOfSecond.Block);
        Assert.True(startOfSecond.Offset > 1, "the page starts at a row of the table");
        int onFirst = broken.Pages[0].Items.OfType<TextItem>().Count(t => t.Node?.Type == "TD" && string.Concat(t.Texts).StartsWith("Spieler", StringComparison.Ordinal));
        Assert.Equal(onFirst + 1, startOfSecond.Offset, "namely the first row that did not fit");
    }

    // ── PDF ──────────────────────────────────────────────────────────────────

    [Test]
    public static void The_pdf_tags_the_table_with_headers_and_their_scope()
    {
        var block = Round();
        block.Table!.Rows[2][2].Clear(); // an empty cell is a cell all the same
        block.Table.Rows[1][0] = [new Inline("FC "), new Inline("Hinterhof") { Link = "https://example.org/fc" }, new Inline(" North") { Language = "en" }];
        var (bytes, _) = PdfExport.Build(Doc(new Block(BlockKind.Heading, "Titel"), block), Samples.Fonts, Samples.Producer, Samples.Date);
        string pdf = Encoding.Latin1.GetString(bytes);
        Assert.Equal(1, Regex.Matches(pdf, "/S /Table ").Count);
        Assert.Equal(1, Regex.Matches(pdf, "/S /Caption ").Count);
        Assert.Equal(4, Regex.Matches(pdf, "/S /TR ").Count);
        Assert.Equal(7, Regex.Matches(pdf, "/S /TH ").Count);
        Assert.Equal(9, Regex.Matches(pdf, "/S /TD ").Count, "the empty cell is there");
        Assert.Equal(3, Regex.Matches(pdf, @"/S /TH (?:(?!endobj).)*?/A << /O /Table /Scope /Column >>", RegexOptions.Singleline).Count);
        Assert.Equal(3, Regex.Matches(pdf, @"/S /TH (?:(?!endobj).)*?/A << /O /Table /Scope /Row >>", RegexOptions.Singleline).Count);
        Assert.Equal(1, Regex.Matches(pdf, @"/S /TH (?:(?!endobj).)*?/A << /O /Table /Scope /Both >>", RegexOptions.Singleline).Count, "the corner names both");

        // The table's children in reading order: the caption, then the rows; each row has four cells.
        var table = Regex.Match(pdf, @"(\d+) 0 obj\s*<< /Type /StructElem /S /Table (?:(?!endobj).)*?/K \[((?:\d+ 0 R ?)+)\]", RegexOptions.Singleline);
        var kids = Regex.Matches(table.Groups[2].Value, @"(\d+) 0 R").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(5, kids.Count);
        Assert.True(Regex.IsMatch(pdf, $@"\b{kids[0]} 0 obj\s*<< /Type /StructElem /S /Caption "), "the caption comes first");
        foreach (string row in kids.Skip(1))
        {
            var tr = Regex.Match(pdf, $@"\b{row} 0 obj\s*<< /Type /StructElem /S /TR (?:(?!endobj).)*?/K \[((?:\d+ 0 R ?)+)\]", RegexOptions.Singleline);
            Assert.Equal(4, Regex.Matches(tr.Groups[1].Value, @"\d+ 0 R").Count, "four cells in a row");
        }

        // The third row: a header cell, a cell, the empty cell, a cell, in that order.
        var third = Regex.Match(pdf, $@"\b{kids[3]} 0 obj\s*<< /Type /StructElem /S /TR (?:(?!endobj).)*?/K \[((?:\d+ 0 R ?)+)\]", RegexOptions.Singleline);
        var cells = Regex.Matches(third.Groups[1].Value, @"(\d+) 0 R").Select(m => m.Groups[1].Value).ToList();
        string Kind(string number) => Regex.Match(pdf, $@"\b{number} 0 obj\s*<< /Type /StructElem /S /(\w+) ").Groups[1].Value;
        Assert.Equal("TH,TD,TD,TD", string.Join(',', cells.Select(Kind)));
        Assert.True(Regex.IsMatch(pdf, $@"\b{cells[2]} 0 obj\s*<< /Type /StructElem /S /TD (?:(?!endobj).)*?/K \[\]", RegexOptions.Singleline), "the empty cell has no content");

        // A link and a language mark in a cell are what they are in a paragraph.
        Assert.True(Regex.IsMatch(pdf, @"/S /Link /P \d+ 0 R(?:(?!endobj).)*?/Type /OBJR", RegexOptions.Singleline), "a link in a cell");
        Assert.True(Regex.IsMatch(pdf, @"/S /Span /P \d+ 0 R(?:(?!endobj).)*?/Lang \(en\)", RegexOptions.Singleline), "a language mark in a cell");
    }

    // ── .docx ────────────────────────────────────────────────────────────────

    [Test]
    public static void The_docx_holds_a_real_table_and_gives_it_back()
    {
        var block = Round(TableWidth.FitOwn);
        block.Table!.Rows[1][0] = [new Inline("FC "), new Inline("Hinterhof") { Link = "https://example.org/fc", Strong = true }, new Inline(" North") { Language = "en", Emphasis = true }];
        block.Table.Rows[2][2].Clear();
        var doc = Doc(new Block(BlockKind.Heading, "Titel"), new Block(BlockKind.Paragraph, "Davor."), block, Round(TableWidth.Even, headerColumn: false, caption: string.Empty));
        doc.Styles.TableHeaderBackground = "#D0E0F0";
        doc.Styles.TableCellBackground = "#FAFAF5";
        doc.Styles.TableCell.SpaceAfter = 14;
        doc.Styles.TableCaption.Size = 10;
        byte[] file = DocxWriter.Write(doc, Samples.Date);
        string xml = Entry(file, "word/document.xml");
        Assert.Equal(2, Regex.Matches(xml, "<w:tbl>").Count);
        Assert.Equal(2, Regex.Matches(xml, "<w:tblHeader />").Count, "each table's first row is its header row");
        Assert.Contains("<w:pStyle w:val=\"Caption\" />", xml);
        Assert.Contains("w:fill=\"D0E0F0\"", xml);
        Assert.Contains("w:fill=\"FAFAF5\"", xml);
        Assert.Contains("<w:jc w:val=\"right\" />", xml);
        Assert.Lacks("gridSpan", xml);
        Assert.Lacks("vMerge", xml);
        Assert.True(Regex.IsMatch(xml, @"</w:tbl><w:p><w:pPr><w:spacing [^>]*/><w:rPr><w:sz w:val=""2"" /></w:rPr></w:pPr></w:p><w:sectPr>"), "a table that ends the text is followed by one empty paragraph");

        var result = DocxReader.Read(file, new StyleSheet());
        Assert.Equal(DocumentSignature.Of(doc), DocumentSignature.Of(result.Document), "what was written comes back");
        Assert.Empty(result.Report.Changed, "nothing changed");
        Assert.Empty(result.Report.Dropped, "nothing dropped");
        var back = result.Document.Blocks[2].Table!;
        Assert.Equal(TableWidth.FitOwn, back.Width);
        Assert.True(back.HeaderColumn);
        Assert.Equal("Left,Center,Right,Right", string.Join(',', back.Columns));
        Assert.Equal("Ergebnisse der 1. Runde", back.Caption);
        Assert.Equal(TableWidth.Even, result.Document.Blocks[3].Table!.Width);
        Assert.Equal("#D0E0F0", result.Document.Styles.TableHeaderBackground);
        Assert.Equal("#FAFAF5", result.Document.Styles.TableCellBackground);
        Assert.Near(14, result.Document.Styles.TableCell.SpaceAfter);
        Assert.Near(10, result.Document.Styles.TableCaption.Size);
        Assert.Equal(DocumentSignature.Of(doc), DocumentSignature.Of(DocxReader.Read(DocxWriter.Write(result.Document, Samples.Date), new StyleSheet()).Document), "and again");
    }

    /// <summary>A docx from elsewhere with the given body, as small as Word accepts.</summary>
    private static byte[] Foreign(string body)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string text)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                writer.Write(text);
            }

            Add("[Content_Types].xml", "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>");
            Add("_rels/.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/></Relationships>");
            Add("word/document.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\"?><w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>" + body + "<w:sectPr/></w:body></w:document>");
        }

        return stream.ToArray();
    }

    private static string Tc(string text, string properties = "", string paragraph = "") =>
        $"<w:tc><w:tcPr>{properties}</w:tcPr><w:p>{paragraph}<w:r><w:rPr><w:b/></w:rPr><w:t>{text}</w:t></w:r></w:p></w:tc>";

    [Test]
    public static void A_simple_table_from_elsewhere_is_kept_and_any_other_is_flattened()
    {
        string simple = "<w:p><w:pPr><w:pStyle w:val=\"Caption\"/></w:pPr><w:r><w:t>Tabelle 1: Runde</w:t></w:r></w:p>" +
                        "<w:tbl><w:tblPr><w:tblW w:w=\"5000\" w:type=\"pct\"/></w:tblPr><w:tblGrid><w:gridCol/><w:gridCol/></w:tblGrid>" +
                        "<w:tr>" + Tc("Name") + Tc("Tore") + "</w:tr>" +
                        "<w:tr>" + Tc("Nord") + "<w:tc><w:p><w:pPr><w:jc w:val=\"right\"/></w:pPr><w:r><w:t>7</w:t></w:r></w:p><w:p><w:r><w:t>davon 2 Elfmeter</w:t></w:r></w:p></w:tc></w:tr></w:tbl><w:p/>";
        var kept = DocxReader.Read(Foreign(simple), new StyleSheet());
        var block = kept.Document.Blocks.Single();
        Assert.Equal(BlockKind.Table, block.Kind);
        var table = block.Table!;
        Assert.Equal("Tabelle 1: Runde", table.Caption, "the caption above is the table's");
        Assert.Equal(2, table.ColumnCount);
        Assert.Equal(TableWidth.FitFull, table.Width);
        Assert.False(table.HeaderColumn);
        Assert.Equal(CellAlign.Right, table.Columns[1]);
        Assert.False(table.Rows[0][0][0].Strong, "a header row's bold is its look");
        Assert.True(table.Rows[1][0][0].Strong, "bold in a cell is strong");
        Assert.Equal("7 davon 2 Elfmeter", DocTable.TextOf(table.Rows[1][1]), "paragraphs of a cell follow on");
        Assert.True(kept.Report.Kept.Contains("1 table"));
        Assert.True(kept.Report.Changed.Any(c => c.Contains("first row was taken as the header row", StringComparison.Ordinal)));
        Assert.True(kept.Report.Changed.Any(c => c.Contains("several paragraphs", StringComparison.Ordinal)));
        Assert.False(kept.Report.Dropped.Any(d => d.Contains("empty paragraph", StringComparison.Ordinal)), "the paragraph Word puts after a table is nothing");

        // Merged cells, ragged rows, a table in a table, more than ten columns: not a simple table.
        string[] others =
        [
            "<w:tbl><w:tr>" + Tc("A", "<w:gridSpan w:val=\"2\"/>") + "</w:tr><w:tr>" + Tc("B") + Tc("C") + "</w:tr></w:tbl>",
            "<w:tbl><w:tr>" + Tc("A", "<w:vMerge w:val=\"restart\"/>") + Tc("B") + "</w:tr><w:tr>" + Tc("", "<w:vMerge/>") + Tc("C") + "</w:tr></w:tbl>",
            "<w:tbl><w:tr>" + Tc("A") + Tc("B") + "</w:tr><w:tr>" + Tc("C") + "</w:tr></w:tbl>",
            "<w:tbl><w:tr><w:tc><w:tbl><w:tr>" + Tc("A") + "</w:tr></w:tbl><w:p/></w:tc>" + Tc("B") + "</w:tr></w:tbl>",
            "<w:tbl><w:tr>" + string.Concat(Enumerable.Range(0, 11).Select(i => Tc("S" + i))) + "</w:tr></w:tbl>",
        ];
        foreach (string other in others)
        {
            var flat = DocxReader.Read(Foreign(other), new StyleSheet());
            Assert.True(flat.Document.Blocks.All(b => b.Kind == BlockKind.Paragraph) && flat.Document.Blocks.Count >= 2, "the cells follow as paragraphs");
            Assert.True(flat.Report.Changed.Any(c => c.Contains("flattened", StringComparison.Ordinal)), "and the report says so");
        }
    }
}
