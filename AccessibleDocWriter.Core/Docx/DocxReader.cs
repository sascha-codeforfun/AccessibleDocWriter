using System.Globalization;
using System.IO;
using System.Xml.Linq;
using AccessibleDocWriter.Core.Checks;
using AccessibleDocWriter.Core.Images;
using AccessibleDocWriter.Core.Model;

namespace AccessibleDocWriter.Core.Docx;

/// <summary>
/// Reads a .docx into the app's own small model. A file this app wrote comes back as it was saved,
/// style sheet included. A file from elsewhere is salvaged: what the model can hold is taken
/// over, the rest is left behind, and the <see cref="ImportReport"/> says which is which. Nothing
/// is ever written back to the file that was read.
/// </summary>
public static class DocxReader
{
    private static readonly XNamespace W = Ooxml.W;
    private static readonly XNamespace R = Ooxml.R;

    /// <param name="file">The .docx file's bytes.</param>
    /// <param name="defaults">The style sheet a document from elsewhere gets.</param>
    /// <param name="transcode">
    /// Turns a picture that is neither PNG nor JPEG into PNG bytes, or returns null when it cannot.
    /// The app passes Windows' own decoders here; without it such pictures are left behind.
    /// </param>
    /// <param name="strict">
    /// True for a file Windows marks as downloaded. A picture that has its SVG beside it is then drawn
    /// anew from the SVG, so the page shows what the PDF will draw whatever the file paired the SVG
    /// with; that takes a moment, which a file of the user's own is spared. The caller also passes a
    /// stricter <paramref name="transcode"/> for such a file.
    /// </param>
    public static ImportResult Read(byte[] file, StyleSheet defaults, Func<byte[], byte[]?>? transcode = null, bool strict = false)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        try
        {
            using var package = new PackageGate(file);
            return new Reader(package, defaults, transcode, strict).Run();
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or FormatException or OverflowException or InvalidOperationException)
        {
            throw new DocxImportException("The file could not be read: " + ex.Message, ex);
        }
        catch (Exception ex) when (ex is not DocxImportException)
        {
            // A file from elsewhere may be built in ways nobody foresaw. Whatever goes wrong while it is
            // read, it is this file that is not opened; the app and the document in it stay as they are.
            throw new DocxImportException("The file could not be read: it is damaged, or built in a way this app does not expect (" + ex.GetType().Name + ").", ex);
        }
    }

    public static ImportResult Read(string path, StyleSheet defaults, Func<byte[], byte[]?>? transcode = null, bool strict = false)
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            throw new DocxImportException($"The file could not be opened: {ex.Message}", ex);
        }

        return Read(bytes, defaults, transcode, strict);
    }

    private sealed class StyleInfo
    {
        public string Name = string.Empty;
        public string? BasedOn;
        public int? Outline;
        public int? NumId;
        public int? Level;
        public bool? Bold;
        public double? Size;
    }

    /// <summary>What a paragraph's text looked like in the file, for telling formatting from structure.</summary>
    private sealed class Seen
    {
        public bool AllBold = true;
        public double MaxSize;
        public bool AnyText;
    }

    private sealed class Reader(PackageGate package, StyleSheet defaults, Func<byte[], byte[]?>? transcode, bool strict)
    {
        private readonly Document doc = new() { Styles = defaults.Clone(), Language = string.Empty };
        private readonly ImportReport report = new();
        private readonly Dictionary<string, StyleInfo> styles = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Dictionary<int, bool>> numbering = new(StringComparer.Ordinal); // numId → level → ordered
        private readonly Dictionary<string, DocImage> pictures = new(StringComparer.OrdinalIgnoreCase);
        private readonly SortedDictionary<string, int> counts = new(StringComparer.Ordinal);
        private readonly List<Seen> seen = [];
        private readonly SortedSet<string> unusable = new(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, (string Target, string Type, bool External)> relations = [];
        private double defaultSize = 11;

        private void Count(string what, int by = 1) => counts[what] = counts.GetValueOrDefault(what) + by;

        public ImportResult Run()
        {
            string main = package.Relationships(string.Empty).Values.FirstOrDefault(r => r.Type == Ooxml.RelDocument && !r.External).Target ?? "word/document.xml";
            var document = package.LoadXml(main) ?? throw new DocxImportException("The file is not a Word document (it has no document part).");
            var body = document.Root?.Element(W + "body") ?? throw new DocxImportException("The file is not a Word document (its document part has no body).");
            relations = package.Relationships(main);
            string folder = main.Contains('/', StringComparison.Ordinal) ? main[..(main.LastIndexOf('/') + 1)] : string.Empty;

            report.OwnFile = CustomProperty(Ooxml.OwnMark) is not null;
            report.Strict = strict;
            var stylesPart = package.LoadXml(folder + "styles.xml");
            var numberingPart = package.LoadXml(folder + "numbering.xml");
            ReadStyles(stylesPart);
            ReadNumbering(numberingPart);
            Properties(stylesPart, package.LoadXml(folder + "settings.xml"));

            Blocks(body.Elements());

            if (report.OwnFile)
            {
                OwnStyles.Read(doc.Styles, stylesPart, numberingPart, body.Element(W + "sectPr"));
                OwnTableLook();
                OwnHeaderAndFooter(body.Element(W + "sectPr"));
            }
            else if (relations.Values.Any(r => r.Type.EndsWith("/header", StringComparison.Ordinal) || r.Type.EndsWith("/footer", StringComparison.Ordinal)))
            {
                Count("header-footer");
            }

            foreach (var relation in relations.Values)
            {
                if (relation.External && relation.Type != Ooxml.RelHyperlink)
                {
                    Count("external");
                }
            }

            Account();
            if (!report.OwnFile)
            {
                Suggest();
            }

            return new ImportResult(doc, report);
        }

        // ── Styles, numbering, properties ────────────────────────────────────

        private static bool Toggle(XElement? element) =>
            element is not null && (string?)element.Attribute(W + "val") is not ("0" or "false" or "off");

        private static int? Int(XElement? element) =>
            int.TryParse((string?)element?.Attribute(W + "val"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : null;

        private void ReadStyles(XDocument? part)
        {
            if (part?.Root is null)
            {
                return;
            }

            if (Int(part.Root.Element(W + "docDefaults")?.Element(W + "rPrDefault")?.Element(W + "rPr")?.Element(W + "sz")) is { } half)
            {
                defaultSize = half / 2.0;
            }

            foreach (var style in part.Root.Elements(W + "style"))
            {
                if ((string?)style.Attribute(W + "styleId") is not { } id || (string?)style.Attribute(W + "type") is not (null or "paragraph"))
                {
                    continue;
                }

                var pPr = style.Element(W + "pPr");
                var rPr = style.Element(W + "rPr");
                styles[id] = new StyleInfo
                {
                    Name = ((string?)style.Element(W + "name")?.Attribute(W + "val") ?? string.Empty).ToLowerInvariant(),
                    BasedOn = (string?)style.Element(W + "basedOn")?.Attribute(W + "val"),
                    Outline = Int(pPr?.Element(W + "outlineLvl")),
                    NumId = Int(pPr?.Element(W + "numPr")?.Element(W + "numId")),
                    Level = Int(pPr?.Element(W + "numPr")?.Element(W + "ilvl")),
                    Bold = rPr?.Element(W + "b") is { } b ? Toggle(b) : null,
                    Size = Int(rPr?.Element(W + "sz")) is { } size ? size / 2.0 : null,
                };
                if ((string?)style.Attribute(W + "default") == "1" && styles[id].Size is { } normal)
                {
                    defaultSize = normal;
                }
            }
        }

        /// <summary>A property of a style or of the first style it is based on that has it.</summary>
        private T? Inherited<T>(string? id, Func<StyleInfo, T?> get)
            where T : struct
        {
            for (int depth = 0; id is not null && depth < 20 && styles.TryGetValue(id, out var style); depth++, id = style.BasedOn)
            {
                if (get(style) is { } value)
                {
                    return value;
                }
            }

            return null;
        }

        private void ReadNumbering(XDocument? part)
        {
            if (part?.Root is null)
            {
                return;
            }

            var patterns = new Dictionary<string, Dictionary<int, bool>>(StringComparer.Ordinal);
            foreach (var pattern in part.Root.Elements(W + "abstractNum"))
            {
                var levels = new Dictionary<int, bool>();
                foreach (var level in pattern.Elements(W + "lvl"))
                {
                    if (int.TryParse((string?)level.Attribute(W + "ilvl"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int index))
                    {
                        levels[index] = (string?)level.Element(W + "numFmt")?.Attribute(W + "val") is not ("bullet" or "none");
                    }
                }

                patterns[(string?)pattern.Attribute(W + "abstractNumId") ?? string.Empty] = levels;
            }

            foreach (var num in part.Root.Elements(W + "num"))
            {
                string id = (string?)num.Attribute(W + "numId") ?? string.Empty;
                if (patterns.TryGetValue((string?)num.Element(W + "abstractNumId")?.Attribute(W + "val") ?? string.Empty, out var levels))
                {
                    numbering[id] = levels;
                }
            }
        }

        private string? CustomProperty(string name)
        {
            var custom = package.LoadXml("docProps/custom.xml");
            return custom?.Root?.Elements().FirstOrDefault(p => (string?)p.Attribute("name") == name)?.Elements().FirstOrDefault()?.Value;
        }

        private void Properties(XDocument? stylesPart, XDocument? settings)
        {
            var core = package.LoadXml("docProps/core.xml")?.Root;
            doc.Title = (core?.Element(Ooxml.Dc + "title")?.Value ?? string.Empty).Trim();
            doc.Author = (core?.Element(Ooxml.Dc + "creator")?.Value ?? string.Empty).Trim();
            doc.Description = (core?.Element(Ooxml.Dc + "description")?.Value ?? string.Empty).Trim();
            doc.Keywords = (core?.Element(Ooxml.Cp + "keywords")?.Value ?? string.Empty).Trim();

            // The language: the file's property, else the language of its default text, else what Word notes for its fonts.
            string?[] candidates =
            [
                core?.Element(Ooxml.Dc + "language")?.Value,
                (string?)stylesPart?.Root?.Element(W + "docDefaults")?.Element(W + "rPrDefault")?.Element(W + "rPr")?.Element(W + "lang")?.Attribute(W + "val"),
                (string?)settings?.Root?.Element(W + "themeFontLang")?.Attribute(W + "val"),
            ];
            doc.Language = candidates.Select(c => c?.Trim()).FirstOrDefault(LanguageTag.IsValid) ?? string.Empty;
        }

        // ── Blocks ───────────────────────────────────────────────────────────

        /// <summary>The last paragraph in the Caption style, and the block it became: a table right after it takes it as its caption.</summary>
        private (XElement Paragraph, Block Block)? caption;

        private int flattening;

        private void Blocks(IEnumerable<XElement> elements)
        {
            foreach (var element in elements)
            {
                string name = element.Name.LocalName;
                if (element.Name == W + "p")
                {
                    // Word puts an empty paragraph after a table where the text ends or another table follows. It is nothing.
                    if (element.ElementsBeforeSelf().LastOrDefault()?.Name == W + "tbl" && !element.Descendants().Any(d => d.Name.LocalName is "t" or "drawing" or "pict" or "object" or "footnoteReference" or "endnoteReference"))
                    {
                        continue;
                    }

                    Paragraph(element);
                }
                else if (element.Name == W + "tbl")
                {
                    // A table inside one that is flattened is flattened with it: its text stays where it stood, in its cell's place.
                    if (flattening > 0 || !Table(element))
                    {
                        Count("table");
                        flattening++;
                        foreach (var cell in element.Elements(W + "tr").Elements(W + "tc"))
                        {
                            Blocks(cell.Elements());
                        }

                        flattening--;
                    }
                }
                else if (element.Name == W + "sdt")
                {
                    Blocks(element.Element(W + "sdtContent")?.Elements() ?? []);
                }
                else if (name is "customXml" or "ins" or "moveTo" or "smartTag")
                {
                    Blocks(element.Elements());
                }
                else if (name is "del" or "moveFrom")
                {
                    Count("tracked");
                }
            }
        }

        /// <summary>
        /// Keeps a table that is a simple one: at most ten columns, every row with as many cells, nothing
        /// merged, no table inside, and in the cells text only. The first row is its header row. Any
        /// other table is not kept as one (false), and its text follows as paragraphs.
        /// </summary>
        private bool Table(XElement element)
        {
            var rows = element.Elements(W + "tr").Select(tr => tr.Elements(W + "tc").ToList()).Where(cells => cells.Count > 0).ToList();
            if (rows.Count == 0 || rows[0].Count > DocTable.MostColumns || rows.Any(r => r.Count != rows[0].Count)
                || element.Elements().Any(e => e.Name != W + "tr" && e.Name != W + "tblPr" && e.Name != W + "tblGrid" && e.Name.LocalName is not ("bookmarkStart" or "bookmarkEnd" or "proofErr"))
                || element.Elements(W + "tr").Elements().Any(e => e.Name != W + "tc" && e.Name.LocalName is not ("trPr" or "tblPrEx" or "bookmarkStart" or "bookmarkEnd" or "proofErr"))
                || rows.SelectMany(r => r).Elements().Any(e => e.Name != W + "p" && e.Name != W + "tcPr" && e.Name.LocalName is not ("bookmarkStart" or "bookmarkEnd" or "proofErr"))
                || element.Descendants().Any(d => d.Name.LocalName is "gridSpan" or "vMerge" or "hMerge" or "drawing" or "pict" or "object" or "footnoteReference" or "endnoteReference" or "del" or "moveFrom"))
            {
                return false;
            }

            var properties = element.Element(W + "tblPr");
            var table = DocTable.Create(rows[0].Count, rows.Count);
            string? widthType = (string?)properties?.Element(W + "tblW")?.Attribute(W + "type");
            bool fixedLayout = (string?)properties?.Element(W + "tblLayout")?.Attribute(W + "type") == "fixed";
            table.Width = report.OwnFile && fixedLayout ? TableWidth.Even : widthType is null or "auto" or "nil" ? TableWidth.FitOwn : TableWidth.FitFull;
            table.HeaderColumn = report.OwnFile && rows[0].Count > 1 && properties?.Element(W + "tblLook")?.Attribute(W + "firstColumn") is { } first && first.Value is "1" or "true";

            for (int r = 0; r < rows.Count; r++)
            {
                for (int c = 0; c < rows[r].Count; c++)
                {
                    var paragraphs = rows[r][c].Elements(W + "p").ToList();
                    var cell = new Block();
                    int filled = 0;
                    foreach (var paragraph in paragraphs)
                    {
                        string? styleId = (string?)paragraph.Element(W + "pPr")?.Element(W + "pStyle")?.Attribute(W + "val");
                        var state = new InlineState
                        {
                            StyleBold = Inherited(styleId, s => s.Bold) ?? false,
                            StyleSize = Inherited(styleId, s => s.Size) ?? defaultSize,
                            KeepStrong = report.OwnFile || r > 0, // a foreign header row is bold as a matter of look
                        };
                        var part = new Block();
                        Inlines(paragraph.Elements(), part, state, link: null, description: null);
                        Trim(part);
                        if (part.IsEmpty)
                        {
                            continue;
                        }

                        // A cell holds one text: what stood in several paragraphs follows on, a space between.
                        if (filled++ > 0)
                        {
                            cell.Inlines.Add(new Inline(" "));
                        }

                        cell.Inlines.AddRange(part.Inlines);
                    }

                    if (filled > 1)
                    {
                        Count("cell-paragraphs");
                    }

                    table.Rows[r][c] = cell.Inlines;
                }
            }

            // How a column's text is set is read from its cells below the header row.
            int sample = Math.Min(1, rows.Count - 1);
            for (int c = 0; c < rows[sample].Count; c++)
            {
                table.Columns[c] = (string?)rows[sample][c].Elements(W + "p").FirstOrDefault()?.Element(W + "pPr")?.Element(W + "jc")?.Attribute(W + "val") switch
                {
                    "center" => CellAlign.Center,
                    "right" or "end" => CellAlign.Right,
                    _ => CellAlign.Left,
                };
            }

            // A paragraph in the Caption style right above the table is the table's caption.
            if (caption is { } above && ReferenceEquals(element.ElementsBeforeSelf().LastOrDefault(), above.Paragraph)
                && doc.Blocks.Count > 0 && ReferenceEquals(doc.Blocks[^1], above.Block))
            {
                table.Caption = above.Block.PlainText;
                doc.Blocks.RemoveAt(doc.Blocks.Count - 1);
                seen.RemoveAt(seen.Count - 1);
            }

            if (!report.OwnFile && !element.Elements(W + "tr").First().Elements(W + "trPr").Elements(W + "tblHeader").Any())
            {
                Count("table-header");
            }

            table.Tidy();
            doc.Blocks.Add(new Block { Kind = BlockKind.Table, Table = table });
            seen.Add(new Seen());
            return true;
        }

        /// <summary>The colours behind a table's cells and the space around a table, as this app noted them in the file.</summary>
        private void OwnTableLook()
        {
            string[] parts = (CustomProperty(Ooxml.TableMark) ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var fresh = new StyleSheet();
            doc.Styles.TableCell.SpaceBefore = fresh.TableCell.SpaceBefore;
            doc.Styles.TableCell.SpaceAfter = fresh.TableCell.SpaceAfter;
            if (parts.Length != 4)
            {
                return;
            }

            if (Rgb.TryParse("#" + parts[0], out var head))
            {
                doc.Styles.TableHeaderBackground = head.ToString();
            }

            if (Rgb.TryParse("#" + parts[1], out var cell))
            {
                doc.Styles.TableCellBackground = cell.ToString();
            }

            if (double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double before) && before is >= 0 and <= 200)
            {
                doc.Styles.TableCell.SpaceBefore = before;
            }

            if (double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double after) && after is >= 0 and <= 200)
            {
                doc.Styles.TableCell.SpaceAfter = after;
            }
        }

        private void Paragraph(XElement paragraph)
        {
            var pPr = paragraph.Element(W + "pPr");
            string? styleId = (string?)pPr?.Element(W + "pStyle")?.Attribute(W + "val");
            var block = new Block();

            int? outline = Int(pPr?.Element(W + "outlineLvl")) ?? Inherited(styleId, s => s.Outline);
            int? numId = Int(pPr?.Element(W + "numPr")?.Element(W + "numId")) ?? Inherited(styleId, s => s.NumId);
            int level = Int(pPr?.Element(W + "numPr")?.Element(W + "ilvl")) ?? Inherited(styleId, s => s.Level) ?? 0;
            string styleName = styleId is not null && styles.TryGetValue(styleId, out var info) ? info.Name : string.Empty;

            if (styleId == Ooxml.TermStyle)
            {
                block.Kind = BlockKind.Term;
            }
            else if (styleId == Ooxml.DefinitionStyle)
            {
                block.Kind = BlockKind.Definition;
            }
            else if (outline is >= 0 and <= 8)
            {
                block.Kind = BlockKind.Heading;
                block.Level = Math.Min(outline.Value + 1, 6);
                if (outline > 5)
                {
                    Count("deep-heading");
                }
            }
            else if (styleName == "title")
            {
                block.Kind = BlockKind.Heading;
                block.Level = 1;
                Count("title-style");
            }
            else if (numId is > 0)
            {
                bool ordered = numbering.TryGetValue(numId.Value.ToString(CultureInfo.InvariantCulture), out var levels) && levels.TryGetValue(level, out bool o) && o;
                block.Kind = ordered ? BlockKind.NumberItem : BlockKind.BulletItem;
                block.Level = Math.Min(level + 1, 3);
                if (level > 2)
                {
                    Count("deep-list");
                }
            }

            if (pPr?.Element(W + "pageBreakBefore") is { } before && Toggle(before))
            {
                Count("page-break");
            }

            var state = new InlineState
            {
                StyleBold = Inherited(styleId, s => s.Bold) ?? false,
                StyleSize = Inherited(styleId, s => s.Size) ?? defaultSize,
                KeepStrong = block.Kind != BlockKind.Heading,
            };
            Inlines(paragraph.Elements(), block, state, link: null, description: null);
            block.Tidy();
            Trim(block);

            if (!block.IsEmpty)
            {
                doc.Blocks.Add(block);
                seen.Add(state.Seen);
                if (state.Pictures.Count == 0 && block.Kind == BlockKind.Paragraph && (styleId == Ooxml.CaptionStyle || styleName == "caption"))
                {
                    caption = (paragraph, block);
                }
            }
            else if (state.Pictures.Count == 0)
            {
                Count("empty");
            }

            if (state.Pictures.Count > 0 && !block.IsEmpty)
            {
                Count("inline-picture", state.Pictures.Count);
            }

            foreach (var picture in state.Pictures)
            {
                doc.Blocks.Add(new Block { Kind = BlockKind.Image, Image = picture });
                seen.Add(new Seen());
            }
        }

        /// <summary>White space at a block's two ends is dropped.</summary>
        private static void Trim(Block block)
        {
            // A footnote has no text of its own and still stands for something: it is never trimmed away.
            static bool Blank(Inline inline) => !inline.IsNote && string.IsNullOrWhiteSpace(inline.Text);
            while (block.Inlines.Count > 0 && Blank(block.Inlines[0]))
            {
                block.Inlines.RemoveAt(0);
            }

            while (block.Inlines.Count > 0 && Blank(block.Inlines[^1]))
            {
                block.Inlines.RemoveAt(block.Inlines.Count - 1);
            }

            if (block.Inlines.Count > 0)
            {
                block.Inlines[0].Text = block.Inlines[0].Text.TrimStart();
                block.Inlines[^1].Text = block.Inlines[^1].Text.TrimEnd();
            }
        }

        // ── Inlines ──────────────────────────────────────────────────────────

        private sealed class Field
        {
            public string Instruction = string.Empty;
            public bool InResult;
            public string? Link;
        }

        private sealed class InlineState
        {
            public bool StyleBold;
            public double StyleSize;
            public bool KeepStrong;
            public Seen Seen { get; } = new();
            public List<DocImage> Pictures { get; } = [];
            public Stack<Field> Fields { get; } = new();
        }

        private void Inlines(IEnumerable<XElement> elements, Block block, InlineState state, string? link, string? description)
        {
            foreach (var element in elements)
            {
                string name = element.Name.LocalName;
                if (element.Name == W + "r")
                {
                    Run(element, block, state, link, description);
                }
                else if (element.Name == W + "hyperlink")
                {
                    string? target = null;
                    if ((string?)element.Attribute(R + "id") is { } id && relations.TryGetValue(id, out var relation) && relation.External
                        && Links.TryNormalize(relation.Target, out var normalized))
                    {
                        target = normalized;
                    }
                    else
                    {
                        Count("internal-link");
                    }

                    string? tip = ((string?)element.Attribute(W + "tooltip"))?.Trim();
                    Inlines(element.Elements(), block, state, target, string.IsNullOrEmpty(tip) ? null : tip);
                }
                else if (name is "ins" or "moveTo")
                {
                    Count("tracked");
                    Inlines(element.Elements(), block, state, link, description);
                }
                else if (name is "del" or "moveFrom")
                {
                    Count("tracked");
                }
                else if (name is "smartTag" or "fldSimple" or "customXml" or "bdo" or "dir")
                {
                    Inlines(element.Elements(), block, state, link, description);
                }
                else if (element.Name == W + "sdt")
                {
                    Inlines(element.Element(W + "sdtContent")?.Elements() ?? [], block, state, link, description);
                }
            }
        }

        private void Run(XElement run, Block block, InlineState state, string? link, string? description)
        {
            var rPr = run.Element(W + "rPr");
            if (rPr?.Element(W + "vanish") is { } vanish && Toggle(vanish))
            {
                Count("hidden");
                return;
            }

            bool bold = rPr?.Element(W + "b") is { } b ? Toggle(b) : state.StyleBold;
            bool strong = rPr?.Element(W + "b") is { } direct && Toggle(direct);
            bool italic = rPr?.Element(W + "i") is { } i && Toggle(i);
            double size = Int(rPr?.Element(W + "sz")) is { } half ? half / 2.0 : state.StyleSize;
            string? language = (string?)rPr?.Element(W + "lang")?.Attribute(W + "val");
            if (!LanguageTag.IsValid(language) || !LanguageTag.IsValid(doc.Language)
                || LanguageTag.Primary(language!) == LanguageTag.Primary(doc.Language))
            {
                language = null; // only a different language is a mark; a regional variant of the same one is not
            }

            foreach (var child in run.Elements())
            {
                string name = child.Name.LocalName;
                if (child.Name == W + "fldChar")
                {
                    switch ((string?)child.Attribute(W + "fldCharType"))
                    {
                        case "begin":
                            state.Fields.Push(new Field());
                            break;
                        case "separate" when state.Fields.Count > 0:
                            var field = state.Fields.Peek();
                            field.InResult = true;
                            field.Link = FieldLink(field.Instruction);
                            break;
                        case "end" when state.Fields.Count > 0:
                            state.Fields.Pop();
                            break;
                    }

                    continue;
                }

                if (child.Name == W + "instrText")
                {
                    if (state.Fields.Count > 0)
                    {
                        state.Fields.Peek().Instruction += child.Value;
                    }

                    continue;
                }

                // Inside a field only its shown result is text; the instruction is not.
                if (state.Fields.Count > 0 && !state.Fields.Peek().InResult)
                {
                    continue;
                }

                string? text = null;
                switch (name)
                {
                    case "t":
                        text = child.Value;
                        break;
                    case "tab" or "cr":
                        text = " ";
                        break;
                    case "br":
                        if ((string?)child.Attribute(W + "type") is "page" or "column")
                        {
                            Count("page-break");
                        }
                        else
                        {
                            Count("line-break");
                        }

                        text = " ";
                        break;
                    case "noBreakHyphen":
                        text = "‑";
                        break;
                    case "sym":
                        Count("symbol");
                        break;
                    case "footnoteReference" or "endnoteReference":
                        if (Note(name == "endnoteReference", (string?)child.Attribute(W + "id"), state) is { } note)
                        {
                            block.Inlines.Add(note);
                            state.Seen.AnyText = true;
                        }
                        else
                        {
                            Count("note");
                        }

                        break;
                    case "commentReference":
                        Count("comment");
                        break;
                    case "object":
                        Count("object");
                        break;
                    case "drawing" or "pict" or "AlternateContent":
                        Pictures(child, state);
                        break;
                }

                if (string.IsNullOrEmpty(text))
                {
                    continue;
                }

                string? target = link ?? state.Fields.Select(f => f.Link).FirstOrDefault(l => l is not null);
                block.Inlines.Add(new Inline(text)
                {
                    Strong = strong && state.KeepStrong,
                    Emphasis = italic,
                    Language = language,
                    Link = target,
                    LinkDescription = target is null ? null : description,
                });
                if (!string.IsNullOrWhiteSpace(text))
                {
                    state.Seen.AnyText = true;
                    state.Seen.AllBold &= bold;
                    state.Seen.MaxSize = Math.Max(state.Seen.MaxSize, size);
                }
            }
        }

        // ── Footnotes ────────────────────────────────────────────────────────

        private readonly Dictionary<bool, (string Part, Dictionary<string, XElement> Notes)?> noteParts = [];
        private bool inNote;

        /// <summary>
        /// The footnote (or endnote, which becomes a footnote) a reference names, with its text read as
        /// the document's text is: strong, emphasis, links, language marks. Null when it is not there,
        /// is empty, or stands inside another note.
        /// </summary>
        private Inline? Note(bool endnote, string? id, InlineState outer)
        {
            if (id is null || inNote)
            {
                return null;
            }

            if (!noteParts.TryGetValue(endnote, out var part))
            {
                string kind = endnote ? "endnote" : "footnote";
                string? target = relations.Values.FirstOrDefault(r => !r.External && r.Type.EndsWith("/" + kind + "s", StringComparison.Ordinal)).Target;
                var xml = target is null ? null : package.LoadXml(target);
                part = xml?.Root is null ? null : (target!, xml.Root.Elements(W + kind)
                    .Where(n => n.Attribute(W + "type") is null || (string?)n.Attribute(W + "type") == "normal")
                    .GroupBy(n => (string?)n.Attribute(W + "id") ?? string.Empty, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal));
                noteParts[endnote] = part;
            }

            if (part is not { } found || !found.Notes.TryGetValue(id, out var note))
            {
                return null;
            }

            // A note's links are named in the note part's own relationships.
            var text = new Block();
            var state = new InlineState { StyleSize = outer.StyleSize, KeepStrong = true };
            var before = relations;
            relations = package.Relationships(found.Part);
            inNote = true;
            try
            {
                foreach (var paragraph in note.Descendants(W + "p"))
                {
                    if (text.Inlines.Count > 0)
                    {
                        text.Inlines.Add(new Inline(" ")); // a note is one paragraph here
                    }

                    Inlines(paragraph.Elements(), text, state, null, null);
                }
            }
            finally
            {
                relations = before;
                inNote = false;
            }

            Trim(text);
            text.Tidy();
            if (text.IsEmpty)
            {
                return null;
            }

            Count(endnote ? "endnote" : "footnote");
            return new Inline { Note = text.Inlines };
        }

        /// <summary>The address of a HYPERLINK field: its first quoted argument, unless the field only jumps inside the document.</summary>
        private string? FieldLink(string instruction)
        {
            instruction = instruction.Trim();
            if (!instruction.StartsWith("HYPERLINK", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            int open = instruction.IndexOf('"', StringComparison.Ordinal), close = open < 0 ? -1 : instruction.IndexOf('"', open + 1);
            string before = open < 0 ? instruction : instruction[..open];
            if (close < 0 || before.Contains("\\l", StringComparison.Ordinal))
            {
                Count("internal-link");
                return null;
            }

            return Links.TryNormalize(instruction[(open + 1)..close], out var normalized) ? normalized : null;
        }

        // ── Pictures ─────────────────────────────────────────────────────────

        private void Pictures(XElement container, InlineState state)
        {
            if (container.Name == Ooxml.Mc + "AlternateContent")
            {
                // The two branches show the same thing in two ways: only one is read.
                container = container.Element(Ooxml.Mc + "Choice") is { } choice && choice.Descendants(Ooxml.A + "blip").Any()
                    ? choice
                    : container.Element(Ooxml.Mc + "Fallback") ?? container;
            }

            if (container.Descendants(W + "txbxContent").Any())
            {
                Count("text-box");
            }

            foreach (var blip in container.Descendants(Ooxml.A + "blip"))
            {
                var holder = blip.Ancestors().FirstOrDefault(a => a.Name == Ooxml.Wp + "inline" || a.Name == Ooxml.Wp + "anchor");
                var docPr = holder?.Element(Ooxml.Wp + "docPr");
                string? alt = (string?)docPr?.Attribute("descr");
                bool decorative = docPr?.Descendants(Ooxml.Adec + "decorative").Any(d => (string?)d.Attribute("val") == "1") ?? false;
                double? width = long.TryParse((string?)holder?.Element(Ooxml.Wp + "extent")?.Attribute("cx"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long cx) && cx > 0
                    ? cx / 36000.0
                    : null;
                if (holder?.Name == Ooxml.Wp + "anchor")
                {
                    Count("floating-picture");
                }

                string? svg = (string?)blip.Descendants(Ooxml.Asvg + "svgBlip").FirstOrDefault()?.Attribute(R + "embed");
                Picture((string?)blip.Attribute(R + "embed"), (string?)blip.Attribute(R + "link"), alt, decorative, width, state, svg);
            }

            foreach (var data in container.Descendants(Ooxml.V + "imagedata"))
            {
                string? alt = (string?)data.Ancestors(Ooxml.V + "shape").FirstOrDefault()?.Attribute("alt");
                Picture((string?)data.Attribute(R + "id"), null, alt, false, null, state);
            }
        }

        private void Picture(string? embed, string? linked, string? alt, bool decorative, double? widthMm, InlineState state, string? svgEmbed = null)
        {
            if (embed is null || !relations.TryGetValue(embed, out var relation) || relation.External)
            {
                if (linked is not null || embed is not null)
                {
                    Count("linked-picture");
                }

                return;
            }

            if (!pictures.TryGetValue(relation.Target, out var source))
            {
                byte[]? data = package.ReadBytes(relation.Target);
                if (data is not null && ImageReader.Problem(data) is not null)
                {
                    data = transcode?.Invoke(data) is { } converted && ImageReader.Problem(converted) is null ? converted : null;
                }

                if (data is null)
                {
                    Count("unusable-picture");
                    byte[]? refused = package.ReadBytes(relation.Target);
                    unusable.Add(refused is not null && ImageReader.KindOf(refused) is { } kind ? kind : Path.GetExtension(relation.Target).TrimStart('.').ToLowerInvariant());
                    return;
                }

                source = new DocImage { Data = data };
                pictures[relation.Target] = source;

                // The SVG the picture was drawn from: this app stores it under the picture's name, Word names it
                // in the picture itself. It is kept when this app can draw it; else the picture alone is.
                byte[]? svg = package.ReadBytes(Path.ChangeExtension(relation.Target, ".svg"));
                if (svg is null && svgEmbed is not null && relations.TryGetValue(svgEmbed, out var vector) && !vector.External)
                {
                    svg = package.ReadBytes(vector.Target);
                }

                // In a file Windows marks as downloaded the picture is then drawn anew from that SVG, and the
                // file's own PNG let go: the PDF draws the SVG, and what the page shows must be the same drawing,
                // whatever the file paired it with. That takes a moment; a file of the user's own is spared it.
                if (svg is not null && strict && Svg.SvgPicture.Create(svg).Image is { } drawn)
                {
                    source.Data = drawn.Data;
                    source.Svg = svg;
                }
                else if (svg is not null && !strict && Svg.SvgReader.Read(svg).Drawing is not null)
                {
                    source.Svg = svg;
                }
            }

            alt = alt?.Trim();
            state.Pictures.Add(new DocImage { Data = source.Data, Svg = source.Svg, Alt = decorative || string.IsNullOrEmpty(alt) ? null : alt, Decorative = decorative, WidthMm = widthMm });
        }

        // ── This app's own header and footer ─────────────────────────────────

        private void OwnHeaderAndFooter(XElement? section)
        {
            string? footer = CustomProperty(Ooxml.FooterMark);
            doc.Footer.ShowTitle = footer?.Contains("title", StringComparison.Ordinal) ?? true;
            doc.Footer.ShowPageNumbers = footer?.Contains("pages", StringComparison.Ordinal) ?? true;

            string? id = (string?)section?.Elements(W + "headerReference").FirstOrDefault(h => (string?)h.Attribute(W + "type") is null or "default")?.Attribute(R + "id");
            if (id is null || !relations.TryGetValue(id, out var relation) || relation.External || package.LoadXml(relation.Target)?.Root is not { } header)
            {
                return;
            }

            // The header's line is: picture, tab, picture, tab, picture. A picture's place is the number of tabs before it.
            var documentRelations = relations;
            relations = package.Relationships(relation.Target);
            try
            {
                int slot = 0;
                foreach (var run in header.Descendants(W + "r"))
                {
                    slot += run.Elements(W + "tab").Count();
                    var state = new InlineState();
                    foreach (var drawing in run.Elements().Where(e => e.Name.LocalName is "drawing" or "pict" or "AlternateContent"))
                    {
                        Pictures(drawing, state);
                    }

                    if (state.Pictures.Count > 0 && slot <= 2)
                    {
                        var picture = state.Pictures[0];
                        picture.WidthMm = null; // the header's pictures take their height from the style sheet
                        doc.Header.Set(slot, picture);
                    }
                }
            }
            finally
            {
                relations = documentRelations;
            }
        }

        // ── The account ──────────────────────────────────────────────────────

        private static string Plural(int n, string one, string many) => n.ToString(CultureInfo.InvariantCulture) + " " + (n == 1 ? one : many);

        private void Account()
        {
            int Of(Func<Block, bool> which) => doc.Blocks.Count(which);
            void Kept(int n, string one, string many)
            {
                if (n > 0)
                {
                    report.Kept.Add(Plural(n, one, many));
                }
            }

            Kept(Of(b => b.Kind == BlockKind.Heading), "heading", "headings");
            Kept(Of(b => b.Kind == BlockKind.Paragraph), "paragraph", "paragraphs");
            Kept(Of(b => b.IsListItem), "list item", "list items");
            Kept(Of(b => b.Kind is BlockKind.Term or BlockKind.Definition), "term or definition", "terms and definitions");
            Kept(Of(b => b.Kind == BlockKind.Table), "table", "tables");
            Kept(Of(b => b.Kind == BlockKind.Image) + doc.Header.Slots().Count(), "picture", "pictures");
            Kept(doc.Blocks.Sum(b => b.Inlines.Concat(b.Table?.Rows.SelectMany(r => r).SelectMany(c => c) ?? []).Where(i => i.Link is not null).Select(i => i.Link).Distinct().Count()), "link", "links");
            Kept(doc.Blocks.Sum(b => b.Notes.Count()), "footnote", "footnotes");
            // A file this app wrote is accounted for like any other. As it was written it holds nothing the
            // app cannot, and the lists below stay empty; changed in another program since, it may hold a
            // table or a text box, and then that is said and not passed over.
            void Changed(string key, Func<int, string> text)
            {
                if (counts.TryGetValue(key, out int n))
                {
                    report.Changed.Add(text(n));
                }
            }

            void Dropped(string key, Func<int, string> text)
            {
                if (counts.TryGetValue(key, out int n))
                {
                    report.Dropped.Add(text(n));
                }
            }

            Changed("table", n => Plural(n, "table", "tables") + " with merged cells, more than ten columns, a table inside or more than text in " + (n == 1 ? "its" : "their") +
                " cells " + (n == 1 ? "was" : "were") + " flattened: the text of the cells follows as paragraphs, row by row. Check that the order still makes sense.");
            Changed("table-header", n => (n == 1 ? "In 1 table" : "In " + n.ToString(CultureInfo.InvariantCulture) + " tables") + " the first row was taken as the header row. Check that it names the columns.");
            Changed("cell-paragraphs", n => Plural(n, "table cell", "table cells") + " held several paragraphs, which now follow on as one text.");
            Changed("inline-picture", n => Plural(n, "picture", "pictures") + " stood inside a line of text and now " + (n == 1 ? "has" : "have") + " a line of " + (n == 1 ? "its" : "their") + " own, after that paragraph.");
            Changed("floating-picture", n => Plural(n, "picture", "pictures") + " floated beside the text and now " + (n == 1 ? "stands" : "stand") + " in the text's flow. Check the place.");
            Changed("deep-list", n => Plural(n, "list item", "list items") + " deeper than three levels " + (n == 1 ? "was" : "were") + " set to level 3.");
            Changed("deep-heading", n => Plural(n, "heading", "headings") + " below level 6 " + (n == 1 ? "was" : "were") + " set to level 6.");
            Changed("title-style", n => Plural(n, "paragraph", "paragraphs") + " in the Title style became heading 1.");
            Changed("endnote", n => Plural(n, "endnote", "endnotes") + " became " + (n == 1 ? "a footnote" : "footnotes") + ", at the bottom of the page " + (n == 1 ? "it belongs" : "they belong") + " to.");
            Changed("line-break", n => Plural(n, "line break", "line breaks") + " inside paragraphs became " + (n == 1 ? "a space" : "spaces") + ".");
            Changed("tracked", _ => "Tracked changes were taken as accepted: insertions are kept, deletions left out.");
            Changed("internal-link", n => Plural(n, "link", "links") + " to a place inside the document " + (n == 1 ? "is" : "are") + " plain text now.");

            Dropped("empty", n => Plural(n, "empty paragraph", "empty paragraphs") + " (space between blocks comes from the styles).");
            Dropped("page-break", n => Plural(n, "page break", "page breaks") + " (the app breaks pages itself).");
            Dropped("text-box", n => Plural(n, "text box", "text boxes") + ", with the text inside.");
            Dropped("header-footer", _ => "The content of headers and footers. Set up a header and footer under Document.");
            Dropped("note", n => Plural(n, "footnote or endnote", "footnotes or endnotes") + " that " + (n == 1 ? "is" : "are") + " empty or could not be read.");
            Dropped("comment", n => Plural(n, "comment", "comments") + ".");
            Dropped("hidden", n => Plural(n, "stretch", "stretches") + " of hidden text.");
            Dropped("symbol", n => Plural(n, "symbol character", "symbol characters") + " from a symbol font.");
            Dropped("object", n => Plural(n, "embedded object", "embedded objects") + " (a chart, a formula, another file).");
            Dropped("linked-picture", n => Plural(n, "picture", "pictures") + " that the file only links to and does not contain.");
            Dropped("unusable-picture", n => Plural(n, "picture", "pictures") + " in a format the app cannot use" +
                (unusable.Count > 0 ? " (" + string.Join(", ", unusable.Where(u => u.Length > 0)) + ")" : string.Empty) + ". " +
                (strict
                    ? "From a downloaded file only PNG, JPEG and GIF pictures are taken. Insert " + (n == 1 ? "it" : "them") + " yourself as PNG or JPEG; or, if you trust the file, unblock it in its Properties and open it again."
                    : "Insert " + (n == 1 ? "it" : "them") + " again as PNG or JPEG, or allow other picture formats under Settings."));
            Dropped("external", n => Plural(n, "reference", "references") + " to something outside the file (a template, a linked file). The app follows none of them.");
            foreach (var (kind, n) in package.Ignored)
            {
                report.Dropped.Add(Plural(n, kind, kind + "s") + ".");
            }

            // Said of every file from elsewhere, and of the app's own once another program has had it: only then is there any.
            if (!report.OwnFile || report.Changed.Count + report.Dropped.Count > 0)
            {
                report.Dropped.Add("Direct formatting: fonts, sizes, colours, alignment and indents. The document takes its look from the style sheet.");
            }
        }

        /// <summary>Lines that look like headings or list items but are plain paragraphs.</summary>
        private void Suggest()
        {
            var headings = new List<int>();
            var bullets = new List<int>();
            var numbers = new List<int>();
            for (int i = 0; i < doc.Blocks.Count; i++)
            {
                var block = doc.Blocks[i];
                if (block.Kind != BlockKind.Paragraph || block.IsEmpty)
                {
                    continue;
                }

                string text = block.PlainText.Trim();
                if (ImportSuggestion.BulletStart.IsMatch(text))
                {
                    bullets.Add(i);
                }
                else if (ImportSuggestion.NumberStart.IsMatch(text))
                {
                    numbers.Add(i);
                }
                else if (text.Length <= 100 && !text.EndsWith('.') && !text.EndsWith(',') && !text.EndsWith(';')
                         && i < doc.Blocks.Count - 1 && doc.Blocks[i + 1].Kind != BlockKind.Image
                         && seen[i].AnyText && (seen[i].AllBold || seen[i].MaxSize >= defaultSize + 2))
                {
                    headings.Add(i);
                }
            }

            // A single numbered-looking line is more often a date or an abbreviation than a list.
            numbers = numbers.Where(i => numbers.Contains(i - 1) || numbers.Contains(i + 1)).ToList();

            void Add(SuggestionKind kind, List<int> blocks, string what, string result)
            {
                if (blocks.Count > 0)
                {
                    report.Suggestions.Add(new ImportSuggestion
                    {
                        Kind = kind,
                        Blocks = blocks,
                        Text = Plural(blocks.Count, "paragraph", "paragraphs") + " " + what + ". " + result,
                        Examples = blocks.Take(4).Select(b => Short(doc.Blocks[b].PlainText)).ToList(),
                    });
                }
            }

            Add(SuggestionKind.Headings, headings, (headings.Count == 1 ? "looks" : "look") + " like a heading (short, and bold or larger than the text)",
                "Converting makes real headings: level 1 for the first if the document has none yet, level 2 for the others. Adjust the levels afterwards.");
            Add(SuggestionKind.Bullets, bullets, (bullets.Count == 1 ? "starts" : "start") + " with a typed dash or bullet",
                "Converting makes real list items and removes the typed character.");
            Add(SuggestionKind.Numbers, numbers, "start with a typed number or letter",
                "Converting makes a real numbered list and removes the typed numbers.");
        }

        private static string Short(string text)
        {
            text = text.Trim();
            return text.Length <= 60 ? text : text[..59] + "…";
        }
    }
}
