using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using AccessibleDocWriter.Core.Checks;
using AccessibleDocWriter.Core.Images;
using AccessibleDocWriter.Core.Layout;
using AccessibleDocWriter.Core.Model;

namespace AccessibleDocWriter.Core.Docx;

/// <summary>Names shared by the .docx writer and reader.</summary>
internal static class Ooxml
{
    public static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    public static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    public static readonly XNamespace Wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    public static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    public static readonly XNamespace Pic = "http://schemas.openxmlformats.org/drawingml/2006/picture";
    public static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";
    public static readonly XNamespace Ct = "http://schemas.openxmlformats.org/package/2006/content-types";
    public static readonly XNamespace Cp = "http://schemas.openxmlformats.org/package/2006/metadata/core-properties";
    public static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    public static readonly XNamespace DcTerms = "http://purl.org/dc/terms/";
    public static readonly XNamespace Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    public static readonly XNamespace Ep = "http://schemas.openxmlformats.org/officeDocument/2006/extended-properties";
    public static readonly XNamespace Custom = "http://schemas.openxmlformats.org/officeDocument/2006/custom-properties";
    public static readonly XNamespace Vt = "http://schemas.openxmlformats.org/officeDocument/2006/docPropsVTypes";
    public static readonly XNamespace Adec = "http://schemas.microsoft.com/office/drawing/2017/decorative";
    public static readonly XNamespace V = "urn:schemas-microsoft-com:vml";
    public static readonly XNamespace Mc = "http://schemas.openxmlformats.org/markup-compatibility/2006";

    public const string DecorativeUri = "{C183D7F6-B498-43B3-948B-1728B52AA6E4}";

    /// <summary>Word's way (2016 and later) to name an SVG inside a picture; read from Word's files, not written.</summary>
    public static readonly XNamespace Asvg = "http://schemas.microsoft.com/office/drawing/2016/SVG/main";

    /// <summary>This app's own relationship: the SVG a picture's PNG was drawn from. Other programs pass it by.</summary>
    public const string RelSvgSource = "urn:accessibledocwriter:relationships:svg-source";

    /// <summary>The style ids Word itself uses for a footnote's text and for its number.</summary>
    public const string NoteStyle = "FootnoteText";

    public const string NoteReferenceStyle = "FootnoteReference";

    public const string PictureUri = "http://schemas.openxmlformats.org/drawingml/2006/picture";
    public const string RelDocument = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument";
    public const string RelHyperlink = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink";
    public const string RelImage = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/image";
    public const string RelBase = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";

    /// <summary>The custom document property that marks a file as this app's own, and the one that keeps the footer's switches.</summary>
    /// <summary>The app's name as people read it; in a file's properties as the program that wrote it.</summary>
    public const string AppName = "Accessible Document Writer";

    /// <summary>
    /// The custom property by which the app knows a file it wrote. It keeps the name it has had from
    /// the first version, whatever the app is called on screen: a file saved by any version is known.
    /// </summary>
    public const string OwnMark = "AccessibleDocWriter";
    public const string FooterMark = "AccessibleDocWriter.Footer";

    /// <summary>
    /// The custom property that keeps what a table's look has no place for in Word's styles: the colours
    /// behind header cells and cells, and the space above and below a table, as "E3EAF2 FFFFFF 6 10".
    /// </summary>
    public const string TableMark = "AccessibleDocWriter.Table";

    /// <summary>The style ids of a table's header cells and cells, and Word's own for a caption.</summary>
    public const string TableHeaderStyle = "TableHeader";

    public const string TableCellStyle = "TableCell";

    public const string CaptionStyle = "Caption";

    public const string TermStyle = "DefinitionTerm";
    public const string DefinitionStyle = "Definition";
    public const string ListStyle = "ListParagraph";

    /// <summary>Twentieths of a point, Word's unit for lengths.</summary>
    public static string Twips(double points) => ((int)Math.Round(points * 20)).ToString(CultureInfo.InvariantCulture);

    public static string HalfPoints(double points) => ((int)Math.Round(points * 2)).ToString(CultureInfo.InvariantCulture);

    public static string I(long value) => value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>Which list each list item belongs to: its depth as written, and a number that changes with every new list.</summary>
internal static class ListRuns
{
    /// <summary>For every block: its list depth 1 to 3 and its list's number, or (0, 0) when it is not a list item.</summary>
    public static (int Level, int List, bool Ordered)[] Assign(IReadOnlyList<Block> blocks)
    {
        var result = new (int, int, bool)[blocks.Count];
        var open = new List<(int List, bool Ordered)>();
        int next = 0;
        for (int i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            if (block.IsEmpty)
            {
                continue;
            }

            if (!block.IsListItem)
            {
                open.Clear();
                continue;
            }

            bool ordered = block.Kind == BlockKind.NumberItem;
            int level = Math.Clamp(block.Level, 1, Math.Min(3, open.Count + 1));
            if (open.Count > level)
            {
                open.RemoveRange(level, open.Count - level);
            }

            if (open.Count == level && open[^1].Ordered != ordered)
            {
                open.RemoveAt(open.Count - 1);
            }

            while (open.Count < level)
            {
                open.Add((++next, ordered));
            }

            result[i] = (level, open[^1].List, ordered);
        }

        return result;
    }
}

/// <summary>
/// Writes a document as a .docx that Word and LibreOffice open as what it is: headings are the
/// built-in heading styles with their outline levels, lists are real numbering, pictures carry
/// their alternative text or the "decorative" mark, foreign phrases carry their language, and the
/// title and language are in the file's properties. The style sheet becomes the file's styles,
/// so the look travels with the file and can be read back.
/// </summary>
public static class DocxWriter
{
    private const double PointsPerMm = 72.0 / 25.4;
    private const long EmuPerPoint = 12700;

    private static readonly XNamespace W = Ooxml.W;
    private static readonly XNamespace R = Ooxml.R;

    public static byte[] Write(Document document, DateTimeOffset saved)
    {
        ArgumentNullException.ThrowIfNull(document);
        return new Package(document, saved).Build();
    }

    /// <summary>Writes the file whole or not at all.</summary>
    public static void Save(Document document, string path, DateTimeOffset saved) =>
        Export.AtomicFile.Write(path, Write(document, saved), "document", (message, ex) => new IOException(message, ex));

    private sealed class Package(Document doc, DateTimeOffset saved)
    {
        private readonly StyleSheet sheet = doc.Styles;
        private readonly List<(string Name, byte[] Data)> parts = [];
        private readonly Dictionary<string, string> media = new(StringComparer.Ordinal); // a picture's part, by what is in its file
        private readonly HashSet<string> svgMedia = new(StringComparer.Ordinal); // the pictures whose SVG is stored beside them
        private readonly List<XElement> documentRels = [];
        private readonly Dictionary<string, string> hyperlinks = new(StringComparer.Ordinal);
        private int relationId;
        private int drawingId;

        private double ContentWidth => sheet.PageWidthPt - (sheet.MarginLeft + sheet.MarginRight) * PointsPerMm;

        public byte[] Build()
        {
            var lists = ListRuns.Assign(doc.Blocks);
            var body = new XElement(W + "body");

            // A table has no space of its own in Word. The space the style sheet gives it goes to its
            // neighbours instead: after the paragraph above it and before the paragraph below it, where
            // that is more than they have themselves. So the Word file is spaced as the PDF is.
            XElement? above = null;
            TextStyle? aboveStyle = null;
            bool belowTable = false;
            for (int i = 0; i < doc.Blocks.Count; i++)
            {
                var block = doc.Blocks[i];
                if (block.IsEmpty)
                {
                    continue; // no empty paragraphs: space comes from the styles
                }

                if (block.Kind == BlockKind.Table)
                {
                    // Word joins two tables that touch, and wants a paragraph after a table that ends the text:
                    // there an empty one follows. It is the one empty paragraph the app writes, and it reads it as nothing.
                    var next = doc.Blocks.Skip(i + 1).FirstOrDefault(b => !b.IsEmpty);
                    bool captioned = block.Table!.Caption.Trim().Length > 0;
                    if (!captioned && above is not null && aboveStyle is not null && sheet.TableCell.SpaceBefore > aboveStyle.SpaceAfter)
                    {
                        Space(above, "after", sheet.TableCell.SpaceBefore);
                    }

                    Table(block.Table!, body, separate: next is null || (next.Kind == BlockKind.Table && next.Table!.Caption.Trim().Length == 0),
                        captionBefore: belowTable && sheet.TableCell.SpaceAfter > sheet.TableCaption.SpaceBefore ? sheet.TableCell.SpaceAfter : null);
                    above = null;
                    aboveStyle = null;
                    belowTable = true;
                    continue;
                }

                var element = block.Kind == BlockKind.Image
                    ? new XElement(W + "p", new XElement(W + "r", Drawing(block.Image!, documentRels, ContentWidth, null)))
                    : Paragraph(block, lists[i]);
                var style = block.Kind == BlockKind.Image ? sheet.Paragraph : sheet.For(block.Kind, block.Level);
                if (belowTable && sheet.TableCell.SpaceAfter > style.SpaceBefore)
                {
                    Space(element, "before", sheet.TableCell.SpaceAfter);
                }

                body.Add(element);
                above = element;
                aboveStyle = style;
                belowTable = false;
            }

            var section = new XElement(W + "sectPr");
            if (!doc.Header.IsEmpty)
            {
                section.Add(new XElement(W + "headerReference", new XAttribute(W + "type", "default"), new XAttribute(R + "id", HeaderPart())));
            }

            if (!doc.Footer.IsEmpty)
            {
                section.Add(new XElement(W + "footerReference", new XAttribute(W + "type", "default"), new XAttribute(R + "id", FooterPart())));
            }

            section.Add(
                new XElement(W + "pgSz", new XAttribute(W + "w", Ooxml.Twips(sheet.PageWidthPt)), new XAttribute(W + "h", Ooxml.Twips(sheet.PageHeightPt))),
                new XElement(W + "pgMar",
                    new XAttribute(W + "top", Ooxml.Twips(sheet.MarginTop * PointsPerMm)), new XAttribute(W + "right", Ooxml.Twips(sheet.MarginRight * PointsPerMm)),
                    new XAttribute(W + "bottom", Ooxml.Twips(sheet.MarginBottom * PointsPerMm)), new XAttribute(W + "left", Ooxml.Twips(sheet.MarginLeft * PointsPerMm)),
                    new XAttribute(W + "header", "567"), new XAttribute(W + "footer", "567"), new XAttribute(W + "gutter", "0")));
            body.Add(section);

            Add("word/document.xml", new XElement(W + "document", Namespaces(), body));
            Add("word/styles.xml", Styles());
            Add("word/numbering.xml", Numbering(lists));
            if (footnotes.Count > 0)
            {
                FootnotePart();
            }

            Add("word/settings.xml", new XElement(W + "settings", new XAttribute(XNamespace.Xmlns + "w", W),
                footnotes.Count == 0 ? null : new XElement(W + "footnotePr",
                    new XElement(W + "footnote", new XAttribute(W + "id", "-1")), new XElement(W + "footnote", new XAttribute(W + "id", "0"))),
                new XElement(W + "compat", new XElement(W + "compatSetting", new XAttribute(W + "name", "compatibilityMode"),
                    new XAttribute(W + "uri", "http://schemas.microsoft.com/office/word"), new XAttribute(W + "val", "15"))),
                new XElement(W + "themeFontLang", new XAttribute(W + "val", doc.Language))));

            documentRels.Add(Relation("styles", "styles.xml"));
            documentRels.Add(Relation("numbering", "numbering.xml"));
            documentRels.Add(Relation("settings", "settings.xml"));
            Add("word/_rels/document.xml.rels", new XElement(Ooxml.Rel + "Relationships", documentRels));

            Properties();
            Add("_rels/.rels", new XElement(Ooxml.Rel + "Relationships",
                PackageRelation("rId1", Ooxml.RelDocument, "word/document.xml"),
                PackageRelation("rId2", "http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties", "docProps/core.xml"),
                PackageRelation("rId3", Ooxml.RelBase + "extended-properties", "docProps/app.xml"),
                PackageRelation("rId4", Ooxml.RelBase + "custom-properties", "docProps/custom.xml")));
            ContentTypes();
            return Zip();
        }

        // ── Text ─────────────────────────────────────────────────────────────

        private static object[] Namespaces() =>
        [
            new XAttribute(XNamespace.Xmlns + "w", Ooxml.W), new XAttribute(XNamespace.Xmlns + "r", Ooxml.R),
            new XAttribute(XNamespace.Xmlns + "wp", Ooxml.Wp), new XAttribute(XNamespace.Xmlns + "a", Ooxml.A),
            new XAttribute(XNamespace.Xmlns + "pic", Ooxml.Pic),
        ];

        private XElement Paragraph(Block block, (int Level, int List, bool Ordered) list)
        {
            var properties = new XElement(W + "pPr");
            string style = block.Kind switch
            {
                BlockKind.Heading => "Heading" + Ooxml.I(Math.Clamp(block.Level, 1, 6)),
                BlockKind.BulletItem or BlockKind.NumberItem => Ooxml.ListStyle,
                BlockKind.Term => Ooxml.TermStyle,
                BlockKind.Definition => Ooxml.DefinitionStyle,
                _ => string.Empty,
            };
            if (style.Length > 0)
            {
                properties.Add(new XElement(W + "pStyle", new XAttribute(W + "val", style)));
            }

            if (list.List > 0)
            {
                properties.Add(new XElement(W + "numPr",
                    new XElement(W + "ilvl", new XAttribute(W + "val", Ooxml.I(list.Level - 1))),
                    new XElement(W + "numId", new XAttribute(W + "val", Ooxml.I(list.List)))));
            }

            var paragraph = new XElement(W + "p");
            if (properties.HasElements)
            {
                paragraph.Add(properties);
            }

            Runs(paragraph, block.Inlines, documentRels, hyperlinks, inNote: false);
            return paragraph;
        }

        /// <summary>Gives one paragraph a space before or after of its own, in points, over what its style says.</summary>
        private static void Space(XElement paragraph, string side, double points)
        {
            var properties = paragraph.Element(W + "pPr");
            if (properties is null)
            {
                properties = new XElement(W + "pPr");
                paragraph.AddFirst(properties);
            }

            var spacing = properties.Element(W + "spacing");
            if (spacing is null)
            {
                spacing = new XElement(W + "spacing");
                properties.Add(spacing);
            }

            spacing.SetAttributeValue(W + side, Ooxml.Twips(points));
        }

        /// <summary>
        /// Writes a table as Word's own: the caption as a paragraph in the Caption style above it, the
        /// first row marked as the header row that repeats on every page, each cell one paragraph in
        /// the header or the cell style, with the colour behind it.
        /// </summary>
        private void Table(DocTable table, XElement body, bool separate, double? captionBefore)
        {
            string caption = Clean(table.Caption.Trim());
            if (caption.Length > 0)
            {
                var paragraph = new XElement(W + "p",
                    new XElement(W + "pPr", new XElement(W + "pStyle", new XAttribute(W + "val", Ooxml.CaptionStyle))),
                    new XElement(W + "r", TextElement(caption)));
                if (captionBefore is { } before)
                {
                    Space(paragraph, "before", before);
                }

                body.Add(paragraph);
            }

            int columns = Math.Min(table.ColumnCount, DocTable.MostColumns);
            bool fixedWidths = table.Width == TableWidth.Even;

            // The widths Word and LibreOffice start from. Word fits the columns to their text itself; a program
            // that does not is given a fair guess, from the length of each column's longest text.
            var wanted = new double[columns];
            for (int r = 0; r < table.Rows.Count; r++)
            {
                for (int c = 0; c < Math.Min(columns, table.Rows[r].Count); c++)
                {
                    var style = table.IsHeader(r, c) ? sheet.TableHeader : sheet.TableCell;
                    // Capitals and digits are wider than small letters; bold is wider than regular.
                    double ems = DocTable.TextOf(table.Rows[r][c]).Sum(ch => char.IsUpper(ch) || char.IsDigit(ch) ? 0.68 : char.IsWhiteSpace(ch) || char.IsPunctuation(ch) ? 0.34 : 0.52);
                    wanted[c] = Math.Max(wanted[c], (ems * style.Size * (style.Bold ? 1.1 : 1)) + 12);
                }
            }

            string[] widths = Layout.LayoutEngine.ColumnWidths(table.Width, wanted, ContentWidth).Select(Ooxml.Twips).ToArray();
            static XElement Line(string side, string size, string color) => new(W + side,
                new XAttribute(W + "val", "single"), new XAttribute(W + "sz", size), new XAttribute(W + "space", "0"), new XAttribute(W + "color", color));
            static XElement Margin(string side, string width) => new(W + side, new XAttribute(W + "w", width), new XAttribute(W + "type", "dxa"));
            string headInk = Rgb.Parse(sheet.TableHeader.Color, Rgb.Parse(StyleSheet.Ink)).ToString()[1..];

            var element = new XElement(W + "tbl",
                new XElement(W + "tblPr",
                    table.Width == TableWidth.FitOwn
                        ? new XElement(W + "tblW", new XAttribute(W + "w", "0"), new XAttribute(W + "type", "auto"))
                        : new XElement(W + "tblW", new XAttribute(W + "w", "5000"), new XAttribute(W + "type", "pct")),
                    new XElement(W + "tblBorders", Line("bottom", "4", "8A929B"), Line("insideH", "4", "8A929B")),
                    new XElement(W + "tblLayout", new XAttribute(W + "type", fixedWidths ? "fixed" : "autofit")),
                    new XElement(W + "tblCellMar", Margin("top", "50"), Margin("left", "80"), Margin("bottom", "50"), Margin("right", "80")),
                    new XElement(W + "tblLook", new XAttribute(W + "firstRow", "1"), new XAttribute(W + "lastRow", "0"),
                        new XAttribute(W + "firstColumn", table.HeaderColumn ? "1" : "0"), new XAttribute(W + "lastColumn", "0"),
                        new XAttribute(W + "noHBand", "1"), new XAttribute(W + "noVBand", "1"))),
                new XElement(W + "tblGrid", widths.Select(w => new XElement(W + "gridCol", new XAttribute(W + "w", w)))));

            for (int r = 0; r < table.Rows.Count; r++)
            {
                var row = new XElement(W + "tr", new XElement(W + "trPr", new XElement(W + "cantSplit"), r == 0 ? new XElement(W + "tblHeader") : null));
                for (int c = 0; c < columns; c++)
                {
                    bool header = table.IsHeader(r, c);
                    string fill = Rgb.Parse(header ? sheet.TableHeaderBackground : sheet.TableCellBackground, Rgb.White).ToString()[1..];
                    var properties = new XElement(W + "pPr", new XElement(W + "pStyle", new XAttribute(W + "val", header ? Ooxml.TableHeaderStyle : Ooxml.TableCellStyle)));
                    if (table.Columns[c] != CellAlign.Left)
                    {
                        properties.Add(new XElement(W + "jc", new XAttribute(W + "val", table.Columns[c] == CellAlign.Center ? "center" : "right")));
                    }

                    var paragraph = new XElement(W + "p", properties);
                    var cell = c < table.Rows[r].Count ? table.Rows[r][c].Where(i => !i.IsNote).ToList() : [];
                    Runs(paragraph, cell, documentRels, hyperlinks, inNote: true);
                    row.Add(new XElement(W + "tc",
                        new XElement(W + "tcPr",
                            new XElement(W + "tcW", new XAttribute(W + "w", widths[c]), new XAttribute(W + "type", "dxa")),
                            r == 0 ? new XElement(W + "tcBorders", Line("bottom", "8", headInk)) : null,
                            new XElement(W + "shd", new XAttribute(W + "val", "clear"), new XAttribute(W + "color", "auto"), new XAttribute(W + "fill", fill))),
                        paragraph));
                }

                element.Add(row);
            }

            body.Add(element);
            if (separate)
            {
                body.Add(new XElement(W + "p", new XElement(W + "pPr",
                    new XElement(W + "spacing", new XAttribute(W + "before", "0"), new XAttribute(W + "after", "0"), new XAttribute(W + "line", "20"), new XAttribute(W + "lineRule", "exact")),
                    new XElement(W + "rPr", new XElement(W + "sz", new XAttribute(W + "val", "2"))))));
            }
        }

        /// <summary>
        /// Writes inlines as runs into a paragraph: of the document, or of a footnote, whose links are
        /// kept in the footnote part's own relationships. Neighbouring runs of one link go into one
        /// hyperlink element. A footnote in the text becomes Word's reference to it.
        /// </summary>
        private void Runs(XElement paragraph, List<Inline> inlines, List<XElement> rels, Dictionary<string, string> links, bool inNote)
        {
            XElement? link = null;
            string? linkKey = null;
            foreach (var inline in inlines)
            {
                if (inline.IsNote)
                {
                    if (!inNote)
                    {
                        link = null;
                        linkKey = null;
                        paragraph.Add(new XElement(W + "r",
                            new XElement(W + "rPr", new XElement(W + "rStyle", new XAttribute(W + "val", Ooxml.NoteReferenceStyle))),
                            new XElement(W + "footnoteReference", new XAttribute(W + "id", Ooxml.I(Footnote(inline))))));
                    }

                    continue;
                }

                if (inline.Text.Length == 0)
                {
                    continue;
                }

                string? uri = inline.Link is not null && Links.TryNormalize(inline.Link, out var normalized) ? normalized : null;
                string? key = uri is null ? null : uri + "\n" + inline.LinkDescription;
                if (key != linkKey)
                {
                    linkKey = key;
                    link = null;
                    if (uri is not null)
                    {
                        if (!links.TryGetValue(uri, out var id))
                        {
                            id = NextId();
                            links[uri] = id;
                            rels.Add(new XElement(Ooxml.Rel + "Relationship", new XAttribute("Id", id), new XAttribute("Type", Ooxml.RelHyperlink),
                                new XAttribute("Target", uri), new XAttribute("TargetMode", "External")));
                        }

                        link = new XElement(W + "hyperlink", new XAttribute(R + "id", id), new XAttribute(W + "history", "1"));
                        if (!string.IsNullOrWhiteSpace(inline.LinkDescription))
                        {
                            link.Add(new XAttribute(W + "tooltip", inline.LinkDescription!.Trim()));
                        }

                        paragraph.Add(link);
                    }
                }

                var run = new XElement(W + "rPr");
                if (uri is not null)
                {
                    run.Add(new XElement(W + "rStyle", new XAttribute(W + "val", "Hyperlink")));
                }

                if (inline.Strong)
                {
                    run.Add(new XElement(W + "b"), new XElement(W + "bCs"));
                }

                if (inline.Emphasis)
                {
                    run.Add(new XElement(W + "i"), new XElement(W + "iCs"));
                }

                if (LanguageTag.IsValid(inline.Language) && !string.Equals(inline.Language, doc.Language, StringComparison.OrdinalIgnoreCase))
                {
                    run.Add(new XElement(W + "lang", new XAttribute(W + "val", inline.Language!)));
                }

                (link ?? paragraph).Add(new XElement(W + "r", run.HasElements ? run : null, TextElement(inline.Text)));
            }
        }

        // ── Footnotes ────────────────────────────────────────────────────────

        private readonly List<XElement> footnotes = [];
        private readonly List<XElement> footnoteRels = [];
        private readonly Dictionary<string, string> footnoteLinks = new(StringComparer.Ordinal);

        /// <summary>Writes a footnote into the footnote part and returns the number Word knows it by (from 1; Word keeps 0 and -1 for its dividing lines).</summary>
        private int Footnote(Inline inline)
        {
            int id = footnotes.Count + 1;
            var paragraph = new XElement(W + "p",
                new XElement(W + "pPr", new XElement(W + "pStyle", new XAttribute(W + "val", Ooxml.NoteStyle))),
                new XElement(W + "r", new XElement(W + "rPr", new XElement(W + "rStyle", new XAttribute(W + "val", Ooxml.NoteReferenceStyle))), new XElement(W + "footnoteRef")),
                new XElement(W + "r", TextElement(" ")));
            Runs(paragraph, inline.Note!, footnoteRels, footnoteLinks, inNote: true);
            footnotes.Add(new XElement(W + "footnote", new XAttribute(W + "id", Ooxml.I(id)), paragraph));
            return id;
        }

        /// <summary>The footnote part: Word's two dividing lines, then the notes.</summary>
        private void FootnotePart()
        {
            XElement Divider(string type, int id, string mark) =>
                new(W + "footnote", new XAttribute(W + "type", type), new XAttribute(W + "id", Ooxml.I(id)),
                    new XElement(W + "p",
                        new XElement(W + "pPr", new XElement(W + "spacing", new XAttribute(W + "after", "0"), new XAttribute(W + "line", "240"), new XAttribute(W + "lineRule", "auto"))),
                        new XElement(W + "r", new XElement(W + mark))));
            Add("word/footnotes.xml", new XElement(W + "footnotes", Namespaces(),
                Divider("separator", -1, "separator"), Divider("continuationSeparator", 0, "continuationSeparator"), footnotes));
            if (footnoteRels.Count > 0)
            {
                Add("word/_rels/footnotes.xml.rels", new XElement(Ooxml.Rel + "Relationships", footnoteRels));
            }

            documentRels.Add(Relation("footnotes", "footnotes.xml"));
        }

        private static XElement TextElement(string text) =>
            new(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), Clean(text));

        /// <summary>Text as XML can hold it: line ends and tabs become spaces, other control characters go.</summary>
        private static string Clean(string text)
        {
            var sb = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (c is '\r' or '\n' or '\t')
                {
                    sb.Append(' ');
                }
                else if (c >= 0x20 && c != 0xFFFE && c != 0xFFFF)
                {
                    sb.Append(c);
                }
            }

            // A lone half of a surrogate pair is not valid XML.
            for (int i = 0; i < sb.Length; i++)
            {
                if (char.IsHighSurrogate(sb[i]) && i + 1 < sb.Length && char.IsLowSurrogate(sb[i + 1]))
                {
                    i++;
                }
                else if (char.IsSurrogate(sb[i]))
                {
                    sb.Remove(i--, 1);
                }
            }

            return sb.ToString();
        }

        // ── Pictures ─────────────────────────────────────────────────────────

        /// <summary>
        /// A picture in line with the text, the one placement that keeps its place in the reading order.
        /// <paramref name="fixedHeight"/> (points) is for the header's pictures, which are all one height.
        /// </summary>
        private XElement Drawing(DocImage image, List<XElement> rels, double maxWidth, double? fixedHeight)
        {
            // Pictures are told apart by what is in the file: one chosen twice is stored once.
            string content = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(image.Data));
            if (!media.TryGetValue(content, out var target))
            {
                string extension = ImageReader.Detect(image.Data) == ImageFormat.Jpeg ? "jpeg" : "png";
                target = "media/image" + Ooxml.I(media.Count + 1) + "." + extension;
                media[content] = target;
                parts.Add(("word/" + target, image.Data));
            }

            string id = NextId();
            rels.Add(new XElement(Ooxml.Rel + "Relationship", new XAttribute("Id", id), new XAttribute("Type", Ooxml.RelImage), new XAttribute("Target", target)));

            // An SVG travels in the file beside the PNG drawn from it, under the same name, for this app to find
            // again. What a document shows is the PNG: Word and LibreOffice each draw SVG their own way, and a
            // logo with a glow or a gradient on a line came out wrong there. The PDF is where the outlines go.
            if (image.Svg is { Length: > 0 } svg && svgMedia.Add(target))
            {
                string svgTarget = Path.ChangeExtension(target, ".svg");
                parts.Add(("word/" + svgTarget, svg));
                documentRels.Add(new XElement(Ooxml.Rel + "Relationship", new XAttribute("Id", NextId()), new XAttribute("Type", Ooxml.RelSvgSource), new XAttribute("Target", svgTarget)));
            }

            int pixelsWide = 1, pixelsHigh = 1;
            ImageReader.TryGetSize(image.Data, out pixelsWide, out pixelsHigh);
            pixelsWide = Math.Max(1, pixelsWide);
            pixelsHigh = Math.Max(1, pixelsHigh);
            double width, height;
            if (fixedHeight is { } h)
            {
                height = h;
                width = h * pixelsWide / pixelsHigh;
            }
            else
            {
                width = image.WidthMm is > 0 ? image.WidthMm.Value * PointsPerMm : pixelsWide * 0.75;
                height = width * pixelsHigh / pixelsWide;
            }

            if (width > maxWidth)
            {
                height *= maxWidth / width;
                width = maxWidth;
            }

            long cx = (long)Math.Round(width * EmuPerPoint), cy = (long)Math.Round(height * EmuPerPoint);
            int number = ++drawingId;
            XNamespace wp = Ooxml.Wp, a = Ooxml.A, pic = Ooxml.Pic;
            string alt = image.Decorative ? string.Empty : (image.Alt ?? string.Empty).Trim();

            var docPr = new XElement(wp + "docPr", new XAttribute("id", Ooxml.I(number)), new XAttribute("name", "Picture " + Ooxml.I(number)), new XAttribute("descr", alt));
            if (image.Decorative)
            {
                docPr.Add(new XElement(a + "extLst", new XElement(a + "ext", new XAttribute("uri", Ooxml.DecorativeUri),
                    new XElement(Ooxml.Adec + "decorative", new XAttribute(XNamespace.Xmlns + "adec", Ooxml.Adec), new XAttribute("val", "1")))));
            }

            return new XElement(W + "drawing",
                new XElement(wp + "inline", new XAttribute("distT", "0"), new XAttribute("distB", "0"), new XAttribute("distL", "0"), new XAttribute("distR", "0"),
                    new XElement(wp + "extent", new XAttribute("cx", Ooxml.I(cx)), new XAttribute("cy", Ooxml.I(cy))),
                    docPr,
                    new XElement(wp + "cNvGraphicFramePr", new XElement(a + "graphicFrameLocks", new XAttribute("noChangeAspect", "1"))),
                    new XElement(a + "graphic", new XElement(a + "graphicData", new XAttribute("uri", Ooxml.PictureUri),
                        new XElement(pic + "pic",
                            new XElement(pic + "nvPicPr",
                                new XElement(pic + "cNvPr", new XAttribute("id", Ooxml.I(number)), new XAttribute("name", "Picture " + Ooxml.I(number)), new XAttribute("descr", alt)),
                                new XElement(pic + "cNvPicPr")),
                            new XElement(pic + "blipFill", new XElement(a + "blip", new XAttribute(R + "embed", id)), new XElement(a + "stretch", new XElement(a + "fillRect"))),
                            new XElement(pic + "spPr",
                                new XElement(a + "xfrm", new XElement(a + "off", new XAttribute("x", "0"), new XAttribute("y", "0")),
                                    new XElement(a + "ext", new XAttribute("cx", Ooxml.I(cx)), new XAttribute("cy", Ooxml.I(cy)))),
                                new XElement(a + "prstGeom", new XAttribute("prst", "rect"), new XElement(a + "avLst"))))))));
        }

        // ── Header and footer ────────────────────────────────────────────────

        private XElement Tabs() => new(W + "tabs",
            new XElement(W + "tab", new XAttribute(W + "val", "center"), new XAttribute(W + "pos", Ooxml.Twips(ContentWidth / 2))),
            new XElement(W + "tab", new XAttribute(W + "val", "right"), new XAttribute(W + "pos", Ooxml.Twips(ContentWidth))));

        /// <summary>One line: left picture, tab, centre picture, tab, right picture. The reader finds a picture's place by the tabs before it.</summary>
        private string HeaderPart()
        {
            var rels = new List<XElement>();
            var paragraph = new XElement(W + "p", new XElement(W + "pPr", new XElement(W + "pStyle", new XAttribute(W + "val", "Header")), Tabs()));
            double height = sheet.HeaderImageHeight * PointsPerMm;
            DocImage?[] slots = [doc.Header.Left, doc.Header.Center, doc.Header.Right];
            for (int i = 0; i < slots.Length; i++)
            {
                if (i > 0)
                {
                    paragraph.Add(new XElement(W + "r", new XElement(W + "tab")));
                }

                if (slots[i] is { Data.Length: > 0 } image)
                {
                    paragraph.Add(new XElement(W + "r", Drawing(image, rels, ContentWidth / 3, height)));
                }
            }

            Add("word/header1.xml", new XElement(W + "hdr", Namespaces(), paragraph));
            Add("word/_rels/header1.xml.rels", new XElement(Ooxml.Rel + "Relationships", rels));
            string id = NextId();
            documentRels.Add(new XElement(Ooxml.Rel + "Relationship", new XAttribute("Id", id), new XAttribute("Type", Ooxml.RelBase + "header"), new XAttribute("Target", "header1.xml")));
            return id;
        }

        /// <summary>The title on the left; on the right the page number as fields, in the words of the document's language.</summary>
        private string FooterPart()
        {
            var paragraph = new XElement(W + "p", new XElement(W + "pPr", new XElement(W + "pStyle", new XAttribute(W + "val", "Footer")), Tabs()));
            if (doc.Footer.ShowTitle && !string.IsNullOrWhiteSpace(doc.Title))
            {
                paragraph.Add(new XElement(W + "r", TextElement(doc.Title.Trim())));
            }

            if (doc.Footer.ShowPageNumbers)
            {
                paragraph.Add(new XElement(W + "r", new XElement(W + "tab")), new XElement(W + "r", new XElement(W + "tab")));
                string label = LayoutEngine.PageLabel(doc.Language, 7, 9); // 7 and 9 stand in for the two fields
                int page = label.IndexOf('7', StringComparison.Ordinal), pages = label.IndexOf('9', StringComparison.Ordinal);
                Words(label[..page]);
                Field("PAGE");
                Words(label[(page + 1)..pages]);
                Field("NUMPAGES");
                Words(label[(pages + 1)..]);

                void Words(string text)
                {
                    if (text.Length > 0)
                    {
                        paragraph.Add(new XElement(W + "r", TextElement(text)));
                    }
                }

                void Field(string name)
                {
                    paragraph.Add(
                        new XElement(W + "r", new XElement(W + "fldChar", new XAttribute(W + "fldCharType", "begin"))),
                        new XElement(W + "r", new XElement(W + "instrText", new XAttribute(XNamespace.Xml + "space", "preserve"), " " + name + " ")),
                        new XElement(W + "r", new XElement(W + "fldChar", new XAttribute(W + "fldCharType", "separate"))),
                        new XElement(W + "r", TextElement("1")),
                        new XElement(W + "r", new XElement(W + "fldChar", new XAttribute(W + "fldCharType", "end"))));
                }
            }

            Add("word/footer1.xml", new XElement(W + "ftr", Namespaces(), paragraph));
            string id = NextId();
            documentRels.Add(new XElement(Ooxml.Rel + "Relationship", new XAttribute("Id", id), new XAttribute("Type", Ooxml.RelBase + "footer"), new XAttribute("Target", "footer1.xml")));
            return id;
        }

        // ── Styles and numbering ─────────────────────────────────────────────

        private XElement RunProperties(TextStyle style, bool fontAlways = false)
        {
            var rPr = new XElement(W + "rPr");
            if (fontAlways || !string.IsNullOrWhiteSpace(style.Font))
            {
                string font = sheet.FontOf(style);
                rPr.Add(new XElement(W + "rFonts", new XAttribute(W + "ascii", font), new XAttribute(W + "hAnsi", font), new XAttribute(W + "cs", font), new XAttribute(W + "eastAsia", font)));
            }

            // Stated either way, so a style based on a bold one can be regular again.
            rPr.Add(new XElement(W + "b", new XAttribute(W + "val", style.Bold ? "1" : "0")), new XElement(W + "bCs", new XAttribute(W + "val", style.Bold ? "1" : "0")));
            rPr.Add(new XElement(W + "i", new XAttribute(W + "val", style.Italic ? "1" : "0")), new XElement(W + "iCs", new XAttribute(W + "val", style.Italic ? "1" : "0")));
            rPr.Add(new XElement(W + "color", new XAttribute(W + "val", Rgb.Parse(style.Color, Rgb.Parse(StyleSheet.Ink)).ToString()[1..])));
            rPr.Add(new XElement(W + "sz", new XAttribute(W + "val", Ooxml.HalfPoints(style.Size))), new XElement(W + "szCs", new XAttribute(W + "val", Ooxml.HalfPoints(style.Size))));
            return rPr;
        }

        private static XElement Spacing(TextStyle style) => new(W + "spacing",
            new XAttribute(W + "before", Ooxml.Twips(style.SpaceBefore)), new XAttribute(W + "after", Ooxml.Twips(style.SpaceAfter)),
            new XAttribute(W + "line", Ooxml.Twips(style.Size * style.LineHeight)), new XAttribute(W + "lineRule", "atLeast"));

        private XElement ParagraphStyle(string id, string name, TextStyle style, bool isDefault = false, bool keepNext = false, int outline = -1, double indent = 0, bool quick = true)
        {
            var pPr = new XElement(W + "pPr");
            if (keepNext)
            {
                pPr.Add(new XElement(W + "keepNext"), new XElement(W + "keepLines"));
            }

            pPr.Add(Spacing(style));
            if (indent > 0)
            {
                pPr.Add(new XElement(W + "ind", new XAttribute(W + "left", Ooxml.Twips(indent))));
            }

            if (outline >= 0)
            {
                pPr.Add(new XElement(W + "outlineLvl", new XAttribute(W + "val", Ooxml.I(outline))));
            }

            var element = new XElement(W + "style", new XAttribute(W + "type", "paragraph"), new XAttribute(W + "styleId", id));
            if (isDefault)
            {
                element.Add(new XAttribute(W + "default", "1"));
            }

            element.Add(new XElement(W + "name", new XAttribute(W + "val", name)));
            if (!isDefault)
            {
                element.Add(new XElement(W + "basedOn", new XAttribute(W + "val", "Normal")), new XElement(W + "next", new XAttribute(W + "val", keepNext && outline < 0 ? Ooxml.DefinitionStyle : outline >= 0 ? "Normal" : id)));
            }

            if (quick)
            {
                element.Add(new XElement(W + "qFormat"));
            }

            element.Add(pPr, RunProperties(style, fontAlways: isDefault));
            return element;
        }

        private XElement Styles()
        {
            var styles = new XElement(W + "styles", new XAttribute(XNamespace.Xmlns + "w", W),
                new XElement(W + "docDefaults",
                    new XElement(W + "rPrDefault", new XElement(W + "rPr",
                        new XElement(W + "rFonts", new XAttribute(W + "ascii", sheet.Font), new XAttribute(W + "hAnsi", sheet.Font), new XAttribute(W + "cs", sheet.Font), new XAttribute(W + "eastAsia", sheet.Font)),
                        new XElement(W + "sz", new XAttribute(W + "val", Ooxml.HalfPoints(sheet.Paragraph.Size))),
                        new XElement(W + "szCs", new XAttribute(W + "val", Ooxml.HalfPoints(sheet.Paragraph.Size))),
                        new XElement(W + "lang", new XAttribute(W + "val", doc.Language), new XAttribute(W + "eastAsia", doc.Language), new XAttribute(W + "bidi", "ar-SA")))),
                    new XElement(W + "pPrDefault", new XElement(W + "pPr", new XElement(W + "spacing", new XAttribute(W + "after", "0"))))));

            styles.Add(ParagraphStyle("Normal", "Normal", sheet.Paragraph, isDefault: true));
            for (int level = 1; level <= 6; level++)
            {
                styles.Add(ParagraphStyle("Heading" + Ooxml.I(level), "heading " + Ooxml.I(level), sheet.Heading(level), keepNext: true, outline: level - 1));
            }

            styles.Add(ParagraphStyle(Ooxml.ListStyle, "List Paragraph", sheet.ListItem));
            styles.Add(ParagraphStyle(Ooxml.TermStyle, "Definition Term", sheet.Term, keepNext: true));
            styles.Add(ParagraphStyle(Ooxml.DefinitionStyle, "Definition", sheet.Definition, indent: sheet.DefinitionIndent));
            // A cell's paragraph has no space of its own: the space the cell style names is the table's (kept in a property).
            styles.Add(ParagraphStyle(Ooxml.TableHeaderStyle, "Table Header", Unspaced(sheet.TableHeader)));
            styles.Add(ParagraphStyle(Ooxml.TableCellStyle, "Table Cell", Unspaced(sheet.TableCell)));
            styles.Add(ParagraphStyle(Ooxml.CaptionStyle, "caption", sheet.TableCaption, keepNext: true));
            styles.Add(ParagraphStyle(Ooxml.NoteStyle, "footnote text", sheet.Footnote, quick: false));
            styles.Add(ParagraphStyle("Header", "header", sheet.Footer, quick: false));
            styles.Add(ParagraphStyle("Footer", "footer", sheet.Footer, quick: false));
            styles.Add(new XElement(W + "style", new XAttribute(W + "type", "character"), new XAttribute(W + "default", "1"), new XAttribute(W + "styleId", "DefaultParagraphFont"),
                new XElement(W + "name", new XAttribute(W + "val", "Default Paragraph Font")), new XElement(W + "uiPriority", new XAttribute(W + "val", "1")),
                new XElement(W + "semiHidden")));
            styles.Add(new XElement(W + "style", new XAttribute(W + "type", "character"), new XAttribute(W + "styleId", "Hyperlink"),
                new XElement(W + "name", new XAttribute(W + "val", "Hyperlink")), new XElement(W + "basedOn", new XAttribute(W + "val", "DefaultParagraphFont")),
                new XElement(W + "rPr", new XElement(W + "color", new XAttribute(W + "val", Rgb.Parse(sheet.LinkColor, Rgb.Parse("#1A4FA0")).ToString()[1..])),
                    new XElement(W + "u", new XAttribute(W + "val", "single")))));
            styles.Add(new XElement(W + "style", new XAttribute(W + "type", "character"), new XAttribute(W + "styleId", Ooxml.NoteReferenceStyle),
                new XElement(W + "name", new XAttribute(W + "val", "footnote reference")), new XElement(W + "basedOn", new XAttribute(W + "val", "DefaultParagraphFont")),
                new XElement(W + "rPr", new XElement(W + "vertAlign", new XAttribute(W + "val", "superscript")))));
            return styles;
        }

        private static TextStyle Unspaced(TextStyle style)
        {
            var copy = style.Clone();
            copy.SpaceBefore = 0;
            copy.SpaceAfter = 0;
            return copy;
        }

        internal static string BulletText(BulletMark mark) => mark switch { BulletMark.Circle => "◦", BulletMark.Square => "▪", _ => "•" };

        internal static string NumberFormat(NumberMark mark) => mark switch
        {
            NumberMark.LowerLatin => "lowerLetter",
            NumberMark.UpperLatin => "upperLetter",
            NumberMark.LowerRoman => "lowerRoman",
            NumberMark.UpperRoman => "upperRoman",
            _ => "decimal",
        };

        /// <summary>Two patterns, bullets and numbers, three levels each; every list of the document is its own numbering, so each starts at 1.</summary>
        private XElement Numbering((int Level, int List, bool Ordered)[] lists)
        {
            XElement Pattern(int id, bool ordered)
            {
                var pattern = new XElement(W + "abstractNum", new XAttribute(W + "abstractNumId", Ooxml.I(id)),
                    new XElement(W + "multiLevelType", new XAttribute(W + "val", "hybridMultilevel")));
                for (int level = 1; level <= 3; level++)
                {
                    pattern.Add(new XElement(W + "lvl", new XAttribute(W + "ilvl", Ooxml.I(level - 1)),
                        new XElement(W + "start", new XAttribute(W + "val", "1")),
                        new XElement(W + "numFmt", new XAttribute(W + "val", ordered ? NumberFormat(sheet.NumberAt(level)) : "bullet")),
                        new XElement(W + "lvlText", new XAttribute(W + "val", ordered ? "%" + Ooxml.I(level) + "." : BulletText(sheet.BulletAt(level)))),
                        new XElement(W + "lvlJc", new XAttribute(W + "val", "left")),
                        new XElement(W + "pPr", new XElement(W + "ind", new XAttribute(W + "left", Ooxml.Twips(sheet.ListIndent * level)), new XAttribute(W + "hanging", Ooxml.Twips(sheet.ListIndent))))));
                }

                return pattern;
            }

            var numbering = new XElement(W + "numbering", new XAttribute(XNamespace.Xmlns + "w", W), Pattern(0, false), Pattern(1, true));
            foreach (var (list, ordered) in lists.Where(l => l.List > 0).Select(l => (l.List, l.Ordered)).Distinct().OrderBy(l => l.List))
            {
                var num = new XElement(W + "num", new XAttribute(W + "numId", Ooxml.I(list)), new XElement(W + "abstractNumId", new XAttribute(W + "val", ordered ? "1" : "0")));
                if (ordered)
                {
                    for (int level = 0; level < 3; level++)
                    {
                        num.Add(new XElement(W + "lvlOverride", new XAttribute(W + "ilvl", Ooxml.I(level)), new XElement(W + "startOverride", new XAttribute(W + "val", "1"))));
                    }
                }

                numbering.Add(num);
            }

            return numbering;
        }

        // ── Properties and package ───────────────────────────────────────────

        private void Properties()
        {
            string when = saved.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            XNamespace cp = Ooxml.Cp, dc = Ooxml.Dc, terms = Ooxml.DcTerms, xsi = Ooxml.Xsi;
            Add("docProps/core.xml", new XElement(cp + "coreProperties",
                new XAttribute(XNamespace.Xmlns + "cp", cp), new XAttribute(XNamespace.Xmlns + "dc", dc), new XAttribute(XNamespace.Xmlns + "dcterms", terms),
                new XAttribute(XNamespace.Xmlns + "xsi", xsi),
                new XElement(dc + "title", Clean(doc.Title.Trim())),
                new XElement(dc + "creator", Clean(doc.Author.Trim())),
                new XElement(cp + "keywords", Clean(doc.Keywords.Trim())),
                new XElement(dc + "description", Clean(doc.Description.Trim())),
                new XElement(dc + "language", doc.Language),
                new XElement(terms + "created", new XAttribute(xsi + "type", "dcterms:W3CDTF"), when),
                new XElement(terms + "modified", new XAttribute(xsi + "type", "dcterms:W3CDTF"), when)));

            Add("docProps/app.xml", new XElement(Ooxml.Ep + "Properties", new XElement(Ooxml.Ep + "Application", Ooxml.AppName)));

            const string Format = "{D5CDD505-2E9C-101B-9397-08002B2CF9AE}";
            string footer = (doc.Footer.ShowTitle ? "title" : string.Empty) + (doc.Footer.ShowTitle && doc.Footer.ShowPageNumbers ? " " : string.Empty) +
                            (doc.Footer.ShowPageNumbers ? "pages" : string.Empty);
            Add("docProps/custom.xml", new XElement(Ooxml.Custom + "Properties", new XAttribute(XNamespace.Xmlns + "vt", Ooxml.Vt),
                new XElement(Ooxml.Custom + "property", new XAttribute("fmtid", Format), new XAttribute("pid", "2"), new XAttribute("name", Ooxml.OwnMark),
                    new XElement(Ooxml.Vt + "lpwstr", "1")),
                new XElement(Ooxml.Custom + "property", new XAttribute("fmtid", Format), new XAttribute("pid", "3"), new XAttribute("name", Ooxml.FooterMark),
                    new XElement(Ooxml.Vt + "lpwstr", footer.Length > 0 ? footer : "none")),
                new XElement(Ooxml.Custom + "property", new XAttribute("fmtid", Format), new XAttribute("pid", "4"), new XAttribute("name", Ooxml.TableMark),
                    new XElement(Ooxml.Vt + "lpwstr", string.Create(CultureInfo.InvariantCulture,
                        $"{Rgb.Parse(sheet.TableHeaderBackground, Rgb.White).ToString()[1..]} {Rgb.Parse(sheet.TableCellBackground, Rgb.White).ToString()[1..]} {sheet.TableCell.SpaceBefore:R} {sheet.TableCell.SpaceAfter:R}")))));
        }

        private void ContentTypes()
        {
            XNamespace ct = Ooxml.Ct;
            const string Wml = "application/vnd.openxmlformats-officedocument.wordprocessingml.";
            var types = new XElement(ct + "Types",
                new XElement(ct + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                new XElement(ct + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
                new XElement(ct + "Default", new XAttribute("Extension", "png"), new XAttribute("ContentType", "image/png")),
                new XElement(ct + "Default", new XAttribute("Extension", "jpeg"), new XAttribute("ContentType", "image/jpeg")));
            if (svgMedia.Count > 0)
            {
                types.Add(new XElement(ct + "Default", new XAttribute("Extension", "svg"), new XAttribute("ContentType", "image/svg+xml")));
            }

            void Override(string part, string type) =>
                types.Add(new XElement(ct + "Override", new XAttribute("PartName", "/" + part), new XAttribute("ContentType", type)));
            Override("word/document.xml", Wml + "document.main+xml");
            Override("word/styles.xml", Wml + "styles+xml");
            if (footnotes.Count > 0)
            {
                Override("word/footnotes.xml", Wml + "footnotes+xml");
            }

            Override("word/numbering.xml", Wml + "numbering+xml");
            Override("word/settings.xml", Wml + "settings+xml");
            if (parts.Any(p => p.Name == "word/header1.xml"))
            {
                Override("word/header1.xml", Wml + "header+xml");
            }

            if (parts.Any(p => p.Name == "word/footer1.xml"))
            {
                Override("word/footer1.xml", Wml + "footer+xml");
            }

            Override("docProps/core.xml", "application/vnd.openxmlformats-package.core-properties+xml");
            Override("docProps/app.xml", "application/vnd.openxmlformats-officedocument.extended-properties+xml");
            Override("docProps/custom.xml", "application/vnd.openxmlformats-officedocument.custom-properties+xml");
            Add("[Content_Types].xml", types);
        }

        private string NextId() => "rId" + Ooxml.I(++relationId);

        private XElement Relation(string kind, string target) =>
            new(Ooxml.Rel + "Relationship", new XAttribute("Id", NextId()), new XAttribute("Type", Ooxml.RelBase + kind), new XAttribute("Target", target));

        private static XElement PackageRelation(string id, string type, string target) =>
            new(Ooxml.Rel + "Relationship", new XAttribute("Id", id), new XAttribute("Type", type), new XAttribute("Target", target));

        private void Add(string name, XElement root)
        {
            using var ms = new MemoryStream();
            using (var writer = XmlWriter.Create(ms, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = false }))
            {
                new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), root).Save(writer);
            }

            parts.Add((name, ms.ToArray()));
        }

        /// <summary>The package: the content types first, as readers expect; every entry with the save date, so the bytes depend on nothing else.</summary>
        private byte[] Zip()
        {
            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var (name, data) in parts.OrderBy(p => p.Name == "[Content_Types].xml" ? 0 : p.Name == "_rels/.rels" ? 1 : 2).ThenBy(p => p.Name, StringComparer.Ordinal))
                {
                    var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                    var stamp = saved.UtcDateTime;
                    entry.LastWriteTime = new DateTimeOffset(Math.Clamp(stamp.Year, 1980, 2107), stamp.Month, stamp.Day, stamp.Hour, stamp.Minute, stamp.Second / 2 * 2, TimeSpan.Zero);
                    using var stream = entry.Open();
                    stream.Write(data);
                }
            }

            return ms.ToArray();
        }
    }
}
