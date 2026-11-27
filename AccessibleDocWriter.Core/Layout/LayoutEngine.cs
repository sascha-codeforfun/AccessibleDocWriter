using System.Globalization;
using System.Text;
using AccessibleDocWriter.Core.Checks;
using AccessibleDocWriter.Core.Fonts;
using AccessibleDocWriter.Core.Images;
using AccessibleDocWriter.Core.Model;

namespace AccessibleDocWriter.Core.Layout;

/// <summary>
/// Lays a <see cref="Document"/> out on pages: breaks text into lines, stacks the blocks, decides
/// where a page ends, and says for every piece which element of the document's structure it belongs
/// to. A page break is a decision made here and nothing more — it never becomes content, so it can
/// never turn into an empty tag. Lengths are points, measured from a page's top left corner.
/// </summary>
public sealed class LayoutEngine
{
    private const double PointsPerMm = 72.0 / 25.4;

    /// <summary>How far the header's top and the footer's bottom are from the paper's edge.</summary>
    private const double EdgeDistance = 10 * PointsPerMm;

    /// <summary>The least space between the header or footer and the text.</summary>
    private const double BandGap = 4 * PointsPerMm;

    private readonly Document doc;
    private readonly StyleSheet sheet;
    private readonly FontLibrary fonts;
    private readonly LayoutResult result;
    private readonly List<FlowLine> flow = [];
    private readonly Dictionary<(string, bool, bool), IReadOnlyList<FaceChoice>> chains = [];
    private readonly Dictionary<DocImage, PixelImage> pictures = new(ReferenceEqualityComparer.Instance);

    private double pendingSpace;
    private bool firstBlock = true;

    private LayoutEngine(Document doc, FontLibrary fonts)
    {
        this.doc = doc;
        this.fonts = fonts;
        sheet = doc.Styles;
        result = new LayoutResult
        {
            PageWidth = sheet.PageWidthPt,
            PageHeight = sheet.PageHeightPt,
            Root = new StructNode("Document", null),
        };
    }

    public static LayoutResult Run(Document document, FontLibrary fonts)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(fonts);
        var engine = new LayoutEngine(document, fonts);
        if (engine.Chain(engine.sheet.Font, false, false).Count == 0)
        {
            throw new LayoutException($"No usable font was found on this computer (looked for \"{engine.sheet.Font}\" and common fallbacks).");
        }

        engine.Blocks();
        engine.Paginate();
        return engine.result;
    }

    // ── What the column consists of before it is cut into pages ──────────────

    private sealed class FlowLine
    {
        public List<TextItem> Pieces { get; } = [];
        public double Height { get; set; }

        /// <summary>From the line's top to its baseline.</summary>
        public double Ascent { get; set; }

        /// <summary>Space above; not kept at a page's top.</summary>
        public double SpaceBefore { get; set; }

        /// <summary>Never the last thing on a page: the next line stays with it.</summary>
        public bool KeepWithNext { get; set; }

        public ImageItem? Image { get; set; }
        public (string Title, int Level)? Outline { get; set; }

        /// <summary>For a table's row: its cells. For such a line, Offset is the row's number.</summary>
        public RowParts? Row { get; set; }

        /// <summary>On a table's rows below the first: makes the header row again, for the top of a further page.</summary>
        public Func<FlowLine>? Repeat { get; set; }

        /// <summary>The block this line is of, and the character of the block's text it starts with.</summary>
        /// <summary>On a footnote's first line: the note, which is told where it stands once the pages are made.</summary>
        public StructNode? Anchor { get; set; }

        public int Block { get; set; } = -1;
        public int Offset { get; set; }
    }

    /// <summary>How a stretch of text is set and what it belongs to.</summary>
    private sealed record Look(string Family, bool Bold, bool Italic, double Size, Rgb Color, StructNode? Node, string? LinkUri, string? LinkDescription,
        string? Artifact = null, double Rise = 0, bool InNote = false, StructNode? Jump = null);

    /// <summary>One character as it will be drawn: its glyph in the font that has it, and how it may break.</summary>
    private sealed class Cluster
    {
        public required string Text { get; init; }
        public required FaceChoice Choice { get; init; }
        public required ushort Glyph { get; init; }
        public required double Advance { get; init; }
        public required Look Look { get; init; }
        public bool IsSpace { get; init; }
        public bool BreakAfter { get; set; }

        /// <summary>Where the character stands in its block's text; -1 for text that is not a block's (a list label, the footer).</summary>
        public int Source { get; init; } = -1;
    }

    // ── Blocks ───────────────────────────────────────────────────────────────

    private sealed class ListLevel
    {
        public required StructNode List { get; init; }
        public required bool Ordered { get; init; }
        public int Count { get; set; }
        public StructNode? LastBody { get; set; }
    }

    private void Blocks()
    {
        var lists = new List<ListLevel>();
        StructNode? definitions = null, definitionItem = null, definitionLabel = null, definitionBody = null;
        double width = result.PageWidth - (sheet.MarginLeft + sheet.MarginRight) * PointsPerMm;
        double left = sheet.MarginLeft * PointsPerMm;

        for (int index = 0; index < doc.Blocks.Count; index++)
        {
            var block = doc.Blocks[index];
            if (block.IsEmpty)
            {
                continue; // an empty block is a spacing habit, not content: nothing is drawn and nothing is tagged
            }

            if (!block.IsListItem)
            {
                lists.Clear();
            }

            if (block.Kind is not (BlockKind.Term or BlockKind.Definition))
            {
                definitions = definitionItem = definitionLabel = definitionBody = null;
            }

            switch (block.Kind)
            {
                case BlockKind.Heading:
                {
                    int level = Math.Clamp(block.Level, 1, 6);
                    var node = new StructNode("H" + level.ToString(CultureInfo.InvariantCulture), result.Root);
                    int first = flow.Count;
                    Text(block, index, sheet.Heading(level), node, left, width, keepWithNext: true);
                    if (first < flow.Count)
                    {
                        flow[first].Outline = (Collapse(block.PlainText), level);
                    }

                    break;
                }

                case BlockKind.BulletItem or BlockKind.NumberItem:
                {
                    bool ordered = block.Kind == BlockKind.NumberItem;
                    int level = Math.Clamp(block.Level, 1, Math.Min(3, lists.Count + 1));
                    if (lists.Count > level)
                    {
                        lists.RemoveRange(level, lists.Count - level);
                    }

                    if (lists.Count == level && lists[^1].Ordered != ordered)
                    {
                        lists.RemoveAt(lists.Count - 1); // another kind of list at this depth: a new list
                    }

                    while (lists.Count < level)
                    {
                        int depth = lists.Count + 1;
                        var parent = lists.Count == 0 ? result.Root : lists[^1].LastBody ?? result.Root;
                        string numbering = ordered ? NumberingName(sheet.NumberAt(depth)) : sheet.BulletAt(depth).ToString();
                        lists.Add(new ListLevel { List = new StructNode("L", parent) { ListNumbering = numbering }, Ordered = ordered });
                    }

                    var current = lists[^1];
                    current.Count++;
                    var item = new StructNode("LI", current.List);
                    var label = new StructNode("Lbl", item);
                    var body = new StructNode("LBody", item);
                    current.LastBody = body;

                    double indent = sheet.ListIndent * level;
                    int first = flow.Count;
                    Text(block, index, sheet.ListItem, body, left + indent, width - indent, keepWithNext: false);
                    if (first < flow.Count)
                    {
                        Marker(flow[first], MarkerText(ordered, level, current.Count), label, left + indent - sheet.ListIndent);
                    }

                    break;
                }

                case BlockKind.Term:
                {
                    definitions ??= new StructNode("L", result.Root) { ListNumbering = "None" };
                    if (definitionItem is null || definitionBody is not null)
                    {
                        definitionItem = new StructNode("LI", definitions);
                        definitionLabel = null;
                        definitionBody = null;
                    }

                    // Several terms for one definition are one label.
                    definitionLabel ??= new StructNode("Lbl", definitionItem);
                    Text(block, index, sheet.Term, definitionLabel, left, width, keepWithNext: true);
                    break;
                }

                case BlockKind.Definition:
                {
                    definitions ??= new StructNode("L", result.Root) { ListNumbering = "None" };
                    definitionItem ??= new StructNode("LI", definitions);
                    definitionBody ??= new StructNode("LBody", definitionItem);
                    double indent = sheet.DefinitionIndent;
                    Text(block, index, sheet.Definition, definitionBody, left + indent, width - indent, keepWithNext: false);
                    break;
                }

                case BlockKind.Image:
                    Picture(block.Image!, index, left, width);
                    break;

                case BlockKind.Table:
                    Table(block.Table!, index, left, width);
                    break;

                default:
                    Text(block, index, sheet.Paragraph, new StructNode("P", result.Root), left, width, keepWithNext: false);
                    break;
            }
        }
    }

    private static string NumberingName(NumberMark mark) => mark switch
    {
        NumberMark.LowerLatin => "LowerAlpha",
        NumberMark.UpperLatin => "UpperAlpha",
        _ => mark.ToString(),
    };

    private string MarkerText(bool ordered, int level, int number)
    {
        if (!ordered)
        {
            string[] candidates = sheet.BulletAt(level) switch
            {
                BulletMark.Circle => ["◦", "○", "o"],
                BulletMark.Square => ["▪", "■", "-"],
                _ => ["•", "●", "-"],
            };
            var chain = Chain(sheet.FontOf(sheet.ListItem), false, false);
            return candidates.FirstOrDefault(c => chain.Any(f => f.Face.GlyphOf(char.ConvertToUtf32(c, 0)) != 0)) ?? "-";
        }

        return sheet.NumberAt(level) switch
        {
            NumberMark.LowerLatin => Letters(number).ToLowerInvariant() + ".",
            NumberMark.UpperLatin => Letters(number) + ".",
            NumberMark.LowerRoman => Roman(number).ToLowerInvariant() + ".",
            NumberMark.UpperRoman => Roman(number) + ".",
            _ => number.ToString(CultureInfo.InvariantCulture) + ".",
        };
    }

    internal static string Letters(int number)
    {
        var sb = new StringBuilder();
        for (; number > 0; number = (number - 1) / 26)
        {
            sb.Insert(0, (char)('A' + (number - 1) % 26));
        }

        return sb.ToString();
    }

    internal static string Roman(int number)
    {
        if (number is <= 0 or >= 4000)
        {
            return number.ToString(CultureInfo.InvariantCulture);
        }

        (int Value, string Text)[] parts =
        [
            (1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"), (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I"),
        ];
        var sb = new StringBuilder();
        foreach (var (value, text) in parts)
        {
            for (; number >= value; number -= value)
            {
                sb.Append(text);
            }
        }

        return sb.ToString();
    }

    /// <summary>The block's own space above, or the space the block before left below it, whichever is larger.</summary>
    private double TakeSpace(TextStyle style)
    {
        double space = firstBlock ? 0 : Math.Max(pendingSpace, style.SpaceBefore);
        firstBlock = false;
        pendingSpace = style.SpaceAfter;
        return space;
    }

    // ── Text ─────────────────────────────────────────────────────────────────

    private void Text(Block block, int blockIndex, TextStyle style, StructNode node, double x, double width, bool keepWithNext)
    {
        var clusters = new List<Cluster>();
        Runs(block.Inlines, style, node, clusters, blockIndex, inNote: false);
        Trim(clusters);
        MarkBreaks(clusters);
        if (clusters.Count == 0)
        {
            return;
        }

        double space = TakeSpace(style);
        int start = 0;
        bool first = true;
        while (start < clusters.Count)
        {
            int end = LineEnd(clusters, start, width);
            var line = LineOf(clusters, start, end, x, style.LineHeight);
            line.SpaceBefore = first ? space : 0;
            line.KeepWithNext = keepWithNext;
            line.Block = blockIndex;
            line.Offset = Math.Max(0, clusters[start].Source);
            flow.Add(line);
            first = false;

            // The next line starts at its first character that is not a space.
            start = end;
            while (start < clusters.Count && clusters[start].IsSpace)
            {
                start++;
            }
        }
    }

    /// <summary>
    /// Shapes a run of inlines into characters: the text of a block, or of a footnote. Neighbouring
    /// runs of one link (or one foreign-language stretch) are one element, however they are styled.
    /// A footnote in the text leaves its raised number here and is itself set aside for the bottom
    /// of the page.
    /// </summary>
    private void Runs(List<Inline> inlines, TextStyle style, StructNode node, List<Cluster> clusters, int blockIndex, bool inNote)
    {
        string family = sheet.FontOf(style);
        var color = Rgb.Parse(style.Color, Rgb.Parse(StyleSheet.Ink));
        var linkColor = Rgb.Parse(sheet.LinkColor, color);
        StructNode? inner = null;
        string? innerKey = null;
        int offset = 0;
        foreach (var inline in inlines)
        {
            if (inline.IsNote)
            {
                if (!inNote)
                {
                    // The number is a reference of its own, not part of a link or a language stretch around it.
                    innerKey = null;
                    inner = null;
                    // In the structure the number is a link inside a reference, and leads to its note.
                    string number = (++noteCount).ToString(CultureInfo.InvariantCulture);
                    var note = Note(inline, number, node, blockIndex);
                    var reference = new StructNode("Reference", node) { Target = note };
                    var mark = NumberLook(family, style, color, new StructNode("Link", reference), inNote: false) with
                    {
                        Jump = note,
                        LinkDescription = string.Format(CultureInfo.InvariantCulture, NoteWord(doc.Language), number),
                    };
                    Shape(number, mark, clusters, offset);
                }

                continue;
            }

            string? uri = inline.Link is not null && Links.TryNormalize(inline.Link, out var normalized) ? normalized : null;
            string? language = LanguageTag.IsValid(inline.Language) && !string.Equals(inline.Language, doc.Language, StringComparison.OrdinalIgnoreCase)
                ? inline.Language
                : null;
            string? key = uri is null && language is null ? null : uri + "\n" + inline.LinkDescription + "\n" + language;
            if (key != innerKey)
            {
                innerKey = key;
                inner = key is null ? null : new StructNode(uri is not null ? "Link" : "Span", node) { Language = language };
            }

            string? description = uri is null ? null : string.IsNullOrWhiteSpace(inline.LinkDescription) ? LinkWords(inlines, inline) : inline.LinkDescription!.Trim();
            var look = new Look(family, style.Bold || inline.Strong, style.Italic || inline.Emphasis, style.Size,
                uri is null ? color : linkColor, inner ?? node, uri, description, InNote: inNote);
            Shape(inline.Text, look, clusters, offset);
            offset += inline.Text.Length;
        }
    }

    // ── Footnotes ────────────────────────────────────────────────────────────

    /// <summary>A footnote's number is this much of the text's size, and raised by this much of it.</summary>
    private const double NumberSize = 0.62, NumberRise = 0.36;

    /// <summary>Room between the text and the line above the footnotes, the line's thickness and length, and the room below it.</summary>
    private const double RuleAbove = 8, RuleThickness = 0.5, RuleLength = 144, RuleBelow = 4;

    private int noteCount;

    /// <summary>The footnotes of each block, as lines ready to be set at the bottom of the block's page.</summary>
    private readonly Dictionary<int, List<FlowLine>> notes = [];

    private static Look NumberLook(string family, TextStyle style, Rgb color, StructNode label, bool inNote) =>
        new(family, false, false, style.Size * NumberSize, color, label, null, null, Rise: style.Size * NumberRise, InNote: inNote);

    /// <summary>
    /// Sets one footnote: its number, then its text, in the footnote style over the full width. In the
    /// structure the note is a child of the block that refers to it, with an identifier of its own,
    /// so it is read where it belongs although it is drawn at the bottom of the page.
    /// </summary>
    private StructNode Note(Inline inline, string number, StructNode block, int blockIndex)
    {
        // The note follows the paragraph or heading that refers to it, as its neighbour and not inside
        // it; in a list item or a definition it stays within the item's body.
        var parent = block.Parent is not null && (block.Type == "P" || block.Type == "Lbl" || (block.Type.Length == 2 && block.Type[0] == 'H')) ? block.Parent : block;
        var style = sheet.Footnote;
        string family = sheet.FontOf(style);
        var color = Rgb.Parse(style.Color, Rgb.Parse(StyleSheet.Ink));
        double left = sheet.MarginLeft * PointsPerMm;
        double width = result.PageWidth - (sheet.MarginLeft + sheet.MarginRight) * PointsPerMm;
        var note = new StructNode("Note", parent) { Id = "fn" + number };
        var clusters = new List<Cluster>();
        Shape(number, NumberLook(family, style, color, new StructNode("Lbl", note), inNote: true), clusters);
        Shape(" ", new Look(family, false, false, style.Size, color, note, null, null, InNote: true), clusters);
        Runs(inline.Note!, style, note, clusters, blockIndex, inNote: true);
        Trim(clusters);
        MarkBreaks(clusters);
        if (!notes.TryGetValue(blockIndex, out var lines))
        {
            notes[blockIndex] = lines = [];
        }

        int start = 0;
        bool first = true;
        while (start < clusters.Count)
        {
            int end = LineEnd(clusters, start, width);
            var line = LineOf(clusters, start, end, left, style.LineHeight);
            line.SpaceBefore = first && lines.Count > 0 ? style.SpaceAfter : 0;
            line.Anchor = first ? note : null;
            lines.Add(line);
            first = false;
            start = end;
            while (start < clusters.Count && clusters[start].IsSpace)
            {
                start++;
            }
        }

        return note;
    }

    /// <summary>What a footnote's number is called for someone who hears it as a link: "Fußnote 1".</summary>
    internal static string NoteWord(string language) => (LanguageTag.IsValid(language) ? LanguageTag.Primary(language) : string.Empty) switch
    {
        "de" => "Fußnote {0}",
        "fr" => "Note de bas de page {0}",
        "it" => "Nota a piè di pagina {0}",
        "es" => "Nota al pie {0}",
        "nl" => "Voetnoot {0}",
        _ => "Footnote {0}",
    };

    private static double HeightOf(List<FlowLine> lines) => lines.Sum(l => l.SpaceBefore + l.Height);

    /// <summary>The words of a whole link, for its description: every neighbouring run that leads to the same address.</summary>
    private static string LinkWords(List<Inline> inlines, Inline part)
    {
        int at = inlines.IndexOf(part), from = at, to = at;
        while (from > 0 && inlines[from - 1].Link == part.Link && !inlines[from - 1].IsNote)
        {
            from--;
        }

        while (to < inlines.Count - 1 && inlines[to + 1].Link == part.Link && !inlines[to + 1].IsNote)
        {
            to++;
        }

        var sb = new StringBuilder();
        for (int i = from; i <= to; i++)
        {
            sb.Append(inlines[i].Text);
        }

        string words = Collapse(sb.ToString());
        return words.Length > 0 ? words : part.Link!;
    }

    private static string Collapse(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private IReadOnlyList<FaceChoice> Chain(string family, bool bold, bool italic)
    {
        if (!chains.TryGetValue((family, bold, italic), out var chain))
        {
            chain = fonts.Chain(family, bold, italic);
            chains[(family, bold, italic)] = chain;
        }

        return chain;
    }

    /// <param name="baseOffset">Where <paramref name="text"/> starts in its block's text; -1 for text that is not a block's.</param>
    private void Shape(string text, Look look, List<Cluster> clusters, int baseOffset = -1)
    {
        var chain = Chain(look.Family, look.Bold, look.Italic);
        int next = 0;
        while (next < text.Length)
        {
            int at = next;
            if (!Rune.TryGetRuneAt(text, at, out var rune))
            {
                next++; // half of a surrogate pair: nothing to draw
                continue;
            }

            next += rune.Utf16SequenceLength;
            int value = rune.Value;
            if (value == '\r' && next < text.Length && text[next] == '\n')
            {
                continue; // the two characters of a Windows line end are one line end
            }

            // Line ends and tabs inside a block are spaces; characters that draw nothing are left out.
            if (value is '\r' or '\n' or '\t' or 0x0B or 0x0C or 0x85 or 0x2028 or 0x2029)
            {
                value = ' ';
            }
            else if (value < 0x20 || (value >= 0x7F && value <= 0x9F) || value is 0xAD or (>= 0x200B and <= 0x200F) or 0x2060 or 0xFEFF)
            {
                continue;
            }

            FaceChoice? found = null;
            ushort glyph = 0;
            foreach (var choice in chain)
            {
                glyph = choice.Face.GlyphOf(value);
                if (glyph != 0)
                {
                    found = choice;
                    break;
                }
            }

            string character = char.ConvertFromUtf32(value);
            if (found is not { } face)
            {
                result.Missing.Add($"U+{value:X4} ({character})");
                continue;
            }

            if (!ReferenceEquals(face.Face, chain[0].Face))
            {
                result.Notes.Add($"\"{face.Face.Family}\" draws characters that \"{chain[0].Face.Family}\" lacks.");
            }

            if (face.FakeBold || face.FakeItalic)
            {
                result.Notes.Add($"\"{face.Face.Family}\" has no {(face.FakeBold ? "bold" : "italic")} face of its own; it is imitated.");
            }

            bool space = value is ' ' or 0x1680 or (>= 0x2000 and <= 0x2006) or 0x2008 or 0x2009 or 0x200A or 0x205F or 0x3000;
            clusters.Add(new Cluster
            {
                Text = character,
                Choice = face,
                Glyph = glyph,
                Advance = face.Face.AdvanceOf(glyph) / 1000.0 * look.Size,
                Look = look,
                IsSpace = space,
                Source = baseOffset < 0 ? -1 : baseOffset + at,
            });
        }
    }

    /// <summary>Spaces at a block's start and end are dropped; a run of spaces inside it stays as written.</summary>
    private static void Trim(List<Cluster> clusters)
    {
        int start = 0;
        while (start < clusters.Count && clusters[start].IsSpace)
        {
            start++;
        }

        clusters.RemoveRange(0, start);
        while (clusters.Count > 0 && clusters[^1].IsSpace)
        {
            clusters.RemoveAt(clusters.Count - 1);
        }
    }

    /// <summary>
    /// Where a line may end: after the last of a run of spaces, and after a hyphen or a slash inside a
    /// word or an address. No-break spaces never.
    /// </summary>
    private static void MarkBreaks(List<Cluster> clusters)
    {
        for (int i = 0; i < clusters.Count - 1; i++)
        {
            var here = clusters[i];
            var next = clusters[i + 1];
            if (here.IsSpace)
            {
                here.BreakAfter = !next.IsSpace;
            }
            else if (here.Text is "-" or "‐" or "–" or "/")
            {
                here.BreakAfter = !next.IsSpace && next.Text != here.Text && i > 0 && !clusters[i - 1].IsSpace;
            }
        }
    }

    /// <summary>The index after the last character of the line that starts at <paramref name="start"/>.</summary>
    private static int LineEnd(List<Cluster> clusters, int start, double width)
    {
        double used = 0;
        int lastBreak = -1;
        for (int i = start; i < clusters.Count; i++)
        {
            var c = clusters[i];

            // Spaces at a line's end hang over the edge; anything else that does not fit ends the line.
            if (!c.IsSpace && used + c.Advance > width + 0.01 && i > start)
            {
                return lastBreak > start ? lastBreak : i; // at the last opportunity, else right here (a long address)
            }

            used += c.Advance;
            if (c.BreakAfter)
            {
                lastBreak = i + 1;
            }
        }

        return clusters.Count;
    }

    private static FlowLine LineOf(List<Cluster> clusters, int start, int end, double x, double lineHeight)
    {
        // Spaces that hang over the line's end take no room. The first of them is written all the same
        // (see below): it is what keeps the last word of this line apart from the first of the next.
        int hanging = end;
        while (end > start && clusters[end - 1].IsSpace)
        {
            end--;
        }

        var line = new FlowLine();
        double at = x;
        TextItem? piece = null;
        Look? pieceLook = null;
        for (int i = start; i < end; i++)
        {
            var c = clusters[i];
            if (piece is null || !ReferenceEquals(piece.Face, c.Choice.Face) || !ReferenceEquals(pieceLook, c.Look))
            {
                piece = new TextItem
                {
                    Face = c.Choice.Face,
                    FakeBold = c.Choice.FakeBold,
                    FakeItalic = c.Choice.FakeItalic,
                    Size = c.Look.Size,
                    Color = c.Look.Color,
                    Node = c.Look.Node,
                    Artifact = c.Look.Artifact,
                    LinkUri = c.Look.LinkUri,
                    LinkDescription = c.Look.LinkDescription,
                    Jump = c.Look.Jump,
                    Rise = c.Look.Rise,
                    InNote = c.Look.InNote,
                    X = at,
                };
                pieceLook = c.Look;
                line.Pieces.Add(piece);
            }

            piece.Glyphs.Add(c.Glyph);
            piece.Texts.Add(c.Text);
            piece.Width += c.Advance;
            at += c.Advance;
        }

        // A line that was broken at a space keeps that space in its text, after its last word and without
        // width: nothing shows, no line or page moves, and a program that reads the text as it is tagged
        // (a screen reader, a converter) gets "2025 kommen" and not "2025kommen". Word's PDFs do the same.
        if (hanging > end && end > start)
        {
            var space = clusters[end];
            if (piece is null || !ReferenceEquals(piece.Face, space.Choice.Face) || !ReferenceEquals(pieceLook, space.Look))
            {
                piece = new TextItem
                {
                    Face = space.Choice.Face,
                    FakeBold = space.Choice.FakeBold,
                    FakeItalic = space.Choice.FakeItalic,
                    Size = space.Look.Size,
                    Color = space.Look.Color,
                    Node = space.Look.Node,
                    Artifact = space.Look.Artifact,
                    LinkUri = space.Look.LinkUri,
                    LinkDescription = space.Look.LinkDescription,
                    Jump = space.Look.Jump,
                    Rise = space.Look.Rise,
                    InNote = space.Look.InNote,
                    X = at,
                };
                line.Pieces.Add(piece);
            }

            piece.Glyphs.Add(space.Glyph);
            piece.Texts.Add(space.Text);
        }

        // The line is as tall as its tallest font asks; every piece sits on the one baseline.
        double ascent = 0, descent = 0, height = 0;
        foreach (var p in line.Pieces)
        {
            double unit = p.Size / p.Face.UnitsPerEm;
            ascent = Math.Max(ascent, p.Face.Ascent * unit);
            descent = Math.Max(descent, p.Face.Descent * unit);
            height = Math.Max(height, Math.Max((p.Face.Ascent + p.Face.Descent + p.Face.LineGap) * unit, p.Size * lineHeight));
        }

        line.Height = height;
        line.Ascent = (height - ascent - descent) / 2 + ascent;
        return line;
    }

    private void Marker(FlowLine line, string text, StructNode label, double x)
    {
        var style = sheet.ListItem;
        var clusters = new List<Cluster>();
        Shape(text, new Look(sheet.FontOf(style), style.Bold, style.Italic, style.Size, Rgb.Parse(style.Color, Rgb.Parse(StyleSheet.Ink)), label, null, null), clusters);
        if (clusters.Count == 0)
        {
            return;
        }

        var marker = LineOf(clusters, 0, clusters.Count, x, style.LineHeight);
        line.Pieces.InsertRange(0, marker.Pieces); // the label is read before the item's text
    }

    // ── Pictures ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Pictures already decoded, by their data: the page breaks are worked out again after every
    /// change to the text, and a picture's pixels are the same each time.
    /// </summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], PixelImage> Decoded = new();

    private PixelImage? Pixels(DocImage image)
    {
        if (!pictures.TryGetValue(image, out var pixels))
        {
            try
            {
                if (!Decoded.TryGetValue(image.Data, out pixels))
                {
                    pixels = ImageReader.Read(image.Data);
                    Decoded.AddOrUpdate(image.Data, pixels);
                }
            }
            catch (FormatException ex)
            {
                throw new LayoutException("A picture cannot be used: " + ex.Message, ex);
            }

            pictures[image] = pixels;
        }

        return pixels;
    }

    private void Picture(DocImage image, int blockIndex, double left, double width)
    {
        var pixels = Pixels(image)!;
        var (top, bottom) = BodyEdges();
        double w = image.WidthMm is > 0 ? image.WidthMm.Value * PointsPerMm : pixels.Width * 0.75; // 96 pixels per inch
        double h = w * pixels.Height / pixels.Width;
        double scale = Math.Min(1, Math.Min(width / w, (bottom - top) / h));
        w *= scale;
        h *= scale;

        var node = image.Decorative ? null : new StructNode("Figure", result.Root) { Alt = (image.Alt ?? string.Empty).Trim() };
        flow.Add(new FlowLine
        {
            Height = h,
            Block = blockIndex,
            SpaceBefore = TakeSpace(sheet.Paragraph),
            Image = new ImageItem { Pixels = pixels, Source = image, Node = node, X = left, Width = w, Height = h },
        });
    }

    // ── Tables ───────────────────────────────────────────────────────────────

    /// <summary>Room around a cell's text, the line under a row, and the stronger one under the header row.</summary>
    private const double CellPadX = 4, CellPadY = 2.5, RowLine = 0.5, HeadLine = 1;

    private static readonly Rgb RowLineColor = new(0x8A, 0x92, 0x9B);

    /// <summary>A table's row as it is drawn: its cells in their order, each with its lines, and the boxes behind them.</summary>
    private sealed class RowParts
    {
        public List<(StructNode? Node, List<(FlowLine Line, double Dy)> Lines)> Cells { get; } = [];
        public List<(double X, double Dy, double Width, double Height, Rgb Color)> Boxes { get; } = [];
    }

    /// <summary>
    /// Sets a table: its caption, then row after row. Every row is one line of the flow, so a table
    /// that fits a page is never split, and one that does not is split between rows only.
    /// </summary>
    private void Table(DocTable table, int blockIndex, double left, double width)
    {
        int columns = Math.Min(table.ColumnCount, DocTable.MostColumns), rows = table.Rows.Count;
        var tableNode = new StructNode("Table", result.Root);
        List<Inline> CellOf(int r, int c) => c < table.Rows[r].Count ? table.Rows[r][c].Where(i => !i.IsNote).ToList() : [];
        TextStyle StyleOf(int r, int c) => table.IsHeader(r, c) ? sheet.TableHeader : sheet.TableCell;

        // The caption stands above the table and stays with it.
        double space;
        string caption = Collapse(table.Caption ?? string.Empty);
        if (caption.Length > 0)
        {
            var style = sheet.TableCaption;
            var look = new Look(sheet.FontOf(style), style.Bold, style.Italic, style.Size, Rgb.Parse(style.Color, Rgb.Parse(StyleSheet.Ink)),
                new StructNode("Caption", tableNode), null, null);
            var clusters = new List<Cluster>();
            Shape(caption, look, clusters);
            MarkBreaks(clusters);
            space = TakeSpace(style);
            bool first = true;
            foreach (var line in Lines(clusters, left, width, CellAlign.Left, style.LineHeight))
            {
                line.SpaceBefore = first ? space : 0;
                line.KeepWithNext = true;
                line.Block = blockIndex;
                flow.Add(line);
                first = false;
            }

            space = style.SpaceAfter;
            pendingSpace = sheet.TableCell.SpaceAfter;
        }
        else
        {
            space = TakeSpace(sheet.TableCell);
        }

        // Every cell's text, shaped once; its width on one line is what the column would like to have.
        var shaped = new List<Cluster>[rows, columns];
        var nodes = new StructNode[rows, columns];
        var natural = new double[columns];
        for (int r = 0; r < rows; r++)
        {
            var rowNode = new StructNode("TR", tableNode);
            for (int c = 0; c < columns; c++)
            {
                bool header = table.IsHeader(r, c);
                nodes[r, c] = new StructNode(header ? "TH" : "TD", rowNode)
                {
                    Scope = !header ? null : r == 0 && c == 0 && table.HeaderColumn ? "Both" : r == 0 ? "Column" : "Row",
                };
                var clusters = shaped[r, c] = [];
                Runs(CellOf(r, c), StyleOf(r, c), nodes[r, c], clusters, blockIndex, inNote: false);
                Trim(clusters);
                MarkBreaks(clusters);
                natural[c] = Math.Max(natural[c], clusters.Sum(x => x.Advance) + 2 * CellPadX + 0.01);
            }
        }

        double[] widths = ColumnWidths(table.Width, natural, width);
        result.TableColumns[blockIndex] = widths;
        double tableWidth = widths.Sum();
        var headBack = Rgb.Parse(sheet.TableHeaderBackground, Rgb.White);
        var cellBack = Rgb.Parse(sheet.TableCellBackground, Rgb.White);
        var headInk = Rgb.Parse(sheet.TableHeader.Color, Rgb.Parse(StyleSheet.Ink));

        FlowLine Row(int r, bool repeated)
        {
            var parts = new RowParts();
            double x = left, tallest = 0;
            for (int c = 0; c < columns; c++)
            {
                var style = StyleOf(r, c);
                List<Cluster> clusters = shaped[r, c];
                if (repeated)
                {
                    // The header row again on a further page is for the eye only: it is drawn, and not read twice.
                    clusters = [];
                    Plain(CellOf(r, c), style, clusters);
                    Trim(clusters);
                    MarkBreaks(clusters);
                }

                var lines = new List<(FlowLine Line, double Dy)>();
                double dy = CellPadY;
                foreach (var line in Lines(clusters, x + CellPadX, Math.Max(1, widths[c] - 2 * CellPadX), table.Columns[c], style.LineHeight))
                {
                    lines.Add((line, dy));
                    dy += line.Height;
                }

                tallest = Math.Max(tallest, Math.Max(dy, CellPadY + style.Size * style.LineHeight));
                parts.Cells.Add((repeated ? null : nodes[r, c], lines));
                x += widths[c];
            }

            double rule = r == 0 ? HeadLine : RowLine, height = tallest + CellPadY;
            x = left;
            for (int c = 0; c < columns; c++)
            {
                var back = table.IsHeader(r, c) ? headBack : cellBack;
                if (!back.Equals(Rgb.White))
                {
                    parts.Boxes.Add((x, 0, widths[c], height, back));
                }

                x += widths[c];
            }

            parts.Boxes.Add((left, height, tableWidth, rule, r == 0 ? headInk : RowLineColor));
            return new FlowLine { Height = height + rule, Block = blockIndex, Offset = r, Row = parts };
        }

        for (int r = 0; r < rows; r++)
        {
            var line = Row(r, repeated: false);
            line.SpaceBefore = r == 0 ? space : 0;
            line.KeepWithNext = r == 0 && rows > 1;
            line.Repeat = r > 0 ? () => Row(0, repeated: true) : null;
            flow.Add(line);
        }
    }

    /// <summary>
    /// The widths of a table's columns. Even: all the same. Fitted: each as wide as its widest cell
    /// on one line; what is left of the text's width is shared out evenly (full width) or left empty
    /// (own width). When the cells want more than there is, the narrow columns keep what they want
    /// and the widest give way and wrap.
    /// </summary>
    internal static double[] ColumnWidths(TableWidth mode, double[] natural, double width)
    {
        int n = natural.Length;
        if (mode == TableWidth.Even || n == 0)
        {
            return Enumerable.Repeat(width / Math.Max(1, n), n).ToArray();
        }

        double total = natural.Sum();
        if (total > width)
        {
            // The cap all columns are held to, found so that the columns fill the width exactly.
            double low = 0, high = natural.Max();
            for (int i = 0; i < 60; i++)
            {
                double cap = (low + high) / 2;
                if (natural.Sum(w => Math.Min(w, cap)) > width)
                {
                    high = cap;
                }
                else
                {
                    low = cap;
                }
            }

            return natural.Select(w => Math.Min(w, low)).ToArray();
        }

        double share = mode == TableWidth.FitFull ? (width - total) / n : 0;
        return natural.Select(w => w + share).ToArray();
    }

    /// <summary>Breaks shaped text into lines of a width, each set left, centred or right within it.</summary>
    private static List<FlowLine> Lines(List<Cluster> clusters, double x, double width, CellAlign align, double lineHeight)
    {
        var lines = new List<FlowLine>();
        int start = 0;
        while (start < clusters.Count)
        {
            int end = LineEnd(clusters, start, width);
            int last = end;
            while (last > start && clusters[last - 1].IsSpace)
            {
                last--;
            }

            double used = 0;
            for (int i = start; i < last; i++)
            {
                used += clusters[i].Advance;
            }

            double shift = align switch { CellAlign.Center => (width - used) / 2, CellAlign.Right => width - used, _ => 0 };
            var line = LineOf(clusters, start, end, x + Math.Max(0, shift), lineHeight);
            line.Offset = Math.Max(0, clusters[start].Source);
            lines.Add(line);
            start = end;
            while (start < clusters.Count && clusters[start].IsSpace)
            {
                start++;
            }
        }

        return lines;
    }

    /// <summary>Shapes inlines as they look, belonging to nothing: text that is drawn and not read.</summary>
    private void Plain(List<Inline> inlines, TextStyle style, List<Cluster> clusters)
    {
        string family = sheet.FontOf(style);
        var color = Rgb.Parse(style.Color, Rgb.Parse(StyleSheet.Ink));
        var linkColor = Rgb.Parse(sheet.LinkColor, color);
        foreach (var inline in inlines)
        {
            bool link = inline.Link is not null && Links.TryNormalize(inline.Link, out _);
            Shape(inline.Text, new Look(family, style.Bold || inline.Strong, style.Italic || inline.Emphasis, style.Size, link ? linkColor : color, null, null, null), clusters);
        }
    }

    /// <summary>Puts a table's row on a page: the boxes behind, then cell by cell the text; an empty cell is there all the same.</summary>
    private static void RowItems(PageLayout layout, RowParts row, double top)
    {
        foreach (var box in row.Boxes)
        {
            layout.Items.Add(new BoxItem { X = box.X, Y = top + box.Dy, Width = box.Width, Height = box.Height, Color = box.Color });
        }

        foreach (var (node, lines) in row.Cells)
        {
            if (lines.Count == 0 && node is not null)
            {
                layout.Items.Add(new MarkItem { Node = node });
            }

            foreach (var (line, dy) in lines)
            {
                Pieces(layout, line, top + dy);
            }
        }
    }

    // ── Pages ────────────────────────────────────────────────────────────────

    private double HeaderHeight => sheet.HeaderImageHeight * PointsPerMm;

    private double FooterLine => sheet.Footer.Size * sheet.Footer.LineHeight;

    /// <summary>The top and bottom of the text's area: the margins, or the header and footer where those reach further in.</summary>
    private (double Top, double Bottom) BodyEdges()
    {
        double top = sheet.MarginTop * PointsPerMm, bottom = sheet.MarginBottom * PointsPerMm;
        if (!doc.Header.IsEmpty)
        {
            top = Math.Max(top, EdgeDistance + HeaderHeight + BandGap);
        }

        if (!doc.Footer.IsEmpty)
        {
            bottom = Math.Max(bottom, EdgeDistance + FooterLine + BandGap);
        }

        return (top, result.PageHeight - bottom);
    }

    private void Paginate()
    {
        var (top, bottom) = BodyEdges();
        var pages = new List<(List<(FlowLine Line, double Y)> Lines, List<int> NoteBlocks)>();
        var page = new List<(FlowLine Line, double Y)>();
        var noteBlocks = new List<int>(); // the blocks whose footnotes stand on this page, in their order
        double y = top;

        // What the footnotes of some blocks take from the bottom of a page: their lines, the line above them, and room around it.
        double Reserve(IEnumerable<int> blocks, int? more = null)
        {
            double height = 0;
            int count = 0;
            foreach (int block in more is { } extra ? blocks.Append(extra) : blocks)
            {
                height += (count++ > 0 ? sheet.Footnote.SpaceAfter : 0) + HeightOf(notes[block]);
            }

            return count == 0 ? 0 : height + RuleAbove + RuleThickness + RuleBelow;
        }

        void Place(FlowLine line)
        {
            double gap = page.Count == 0 ? 0 : line.SpaceBefore;
            page.Add((line, y + gap));
            y += gap + line.Height;
            if (line.Block >= 0 && notes.ContainsKey(line.Block) && !noteBlocks.Contains(line.Block)
                && !pages.Any(p => p.NoteBlocks.Contains(line.Block)))
            {
                noteBlocks.Add(line.Block); // a block's footnotes stand on the page the block begins on
            }
        }

        for (int i = 0; i < flow.Count; i++)
        {
            var line = flow[i];
            double gap = page.Count == 0 ? 0 : line.SpaceBefore;

            // A block is not split across pages: when it does not fit on what is left of the page, it
            // goes to the next page whole, and its footnotes with it. That leaves a page a little
            // emptier at times, and in return what is seen while writing is where the pages end, for
            // certain. Only a block taller than a whole page is broken, line by line, since it fits nowhere.
            double needed = line.Height;
            bool begins = line.Block >= 0 && (i == 0 || flow[i - 1].Block != line.Block);
            int? own = begins && notes.ContainsKey(line.Block) ? line.Block : null;
            if (begins)
            {
                double whole = line.Height;
                for (int j = i + 1; j < flow.Count && flow[j].Block == line.Block; j++)
                {
                    whole += flow[j].SpaceBefore + flow[j].Height;
                }

                if (whole + Reserve([], own) <= bottom - top + 0.01)
                {
                    needed = whole;
                }
            }

            if (page.Count > 0 && y + gap + needed > bottom - Reserve(noteBlocks, own) + 0.01)
            {
                // Lines that must not end a page (a heading, a term) go to the next page with this one.
                var carry = new List<FlowLine>();
                while (page.Count > 1 && page[^1].Line.KeepWithNext)
                {
                    carry.Insert(0, page[^1].Line);
                    page.RemoveAt(page.Count - 1);
                }

                // Their footnotes go with them.
                noteBlocks.RemoveAll(block => carry.Any(c => c.Block == block) && !page.Any(p => p.Line.Block == block));
                pages.Add((page, noteBlocks));
                page = [];
                noteBlocks = [];
                y = top;
                foreach (var kept in carry)
                {
                    Place(kept);
                }

                // A table that goes on over the page starts there with its header row again.
                if (line.Repeat is { } again && !carry.Any(c => c.Block == line.Block))
                {
                    var header = again();
                    header.Offset = line.Offset;
                    Place(header);
                }
            }

            Place(line);
        }

        if (page.Count > 0 || pages.Count == 0)
        {
            pages.Add((page, noteBlocks)); // an empty document is one empty page
        }

        for (int p = 0; p < pages.Count; p++)
        {
            var lines = pages[p].Lines;
            if (p > 0 && lines.Count > 0 && lines[0].Line.Block >= 0)
            {
                result.PageStarts.Add(new PageStart(p, lines[0].Line.Block, lines[0].Line.Offset));
            }

            var layout = new PageLayout();
            HeaderItems(layout);
            foreach (var (line, lineTop) in lines)
            {
                if (line.Outline is { } outline)
                {
                    result.Outline.Add(new OutlineEntry(outline.Title, outline.Level, p, lineTop));
                }

                if (line.Image is { } image)
                {
                    image.Y = lineTop;
                    if (image.Node is not null)
                    {
                        image.Node.BBox = [image.X, result.PageHeight - lineTop - image.Height, image.X + image.Width, result.PageHeight - lineTop];
                    }

                    layout.Items.Add(image);
                }

                if (line.Row is { } row)
                {
                    RowItems(layout, row, lineTop);
                }

                Pieces(layout, line, lineTop);
            }

            // The footnotes stand at the bottom of the text area, under a short line.
            if (pages[p].NoteBlocks.Count > 0)
            {
                double noteTop = bottom - Reserve(pages[p].NoteBlocks) + RuleAbove;
                layout.Items.Add(new RuleItem
                {
                    X = sheet.MarginLeft * PointsPerMm,
                    Y = noteTop,
                    Width = Math.Min(RuleLength, result.PageWidth - (sheet.MarginLeft + sheet.MarginRight) * PointsPerMm),
                    Thickness = RuleThickness,
                    Color = Rgb.Parse(sheet.Footnote.Color, Rgb.Parse(StyleSheet.Ink)),
                    Artifact = "Layout",
                });
                noteTop += RuleThickness + RuleBelow;
                bool further = false;
                foreach (int block in pages[p].NoteBlocks)
                {
                    noteTop += further ? sheet.Footnote.SpaceAfter : 0;
                    further = true;
                    foreach (var line in notes[block])
                    {
                        noteTop += line.SpaceBefore;
                        if (line.Anchor is { } placed)
                        {
                            placed.Place = (p, sheet.MarginLeft * PointsPerMm, noteTop);
                        }

                        Pieces(layout, line, noteTop);
                        noteTop += line.Height;
                    }
                }
            }

            FooterItems(layout, p + 1, pages.Count);
            result.Pages.Add(layout);
        }
    }

    private static void Pieces(PageLayout layout, FlowLine line, double lineTop)
    {
        foreach (var piece in line.Pieces)
        {
            piece.Baseline = lineTop + line.Ascent - piece.Rise;
            piece.Top = lineTop;
            piece.Bottom = lineTop + line.Height;
            layout.Items.Add(piece);
        }
    }

    /// <summary>The header's pictures: left, centre and right, all of one height. Artifacts: a screen reader skips them.</summary>
    private void HeaderItems(PageLayout layout)
    {
        double left = sheet.MarginLeft * PointsPerMm, width = result.PageWidth - (sheet.MarginLeft + sheet.MarginRight) * PointsPerMm;
        foreach (var (slot, image) in doc.Header.Slots())
        {
            if (image.Data.Length == 0)
            {
                continue;
            }

            var pixels = Pixels(image)!;
            double h = HeaderHeight, w = h * pixels.Width / pixels.Height;
            if (w > width / 3)
            {
                h *= width / 3 / w; // a wide logo is made lower, so three pictures never meet
                w = width / 3;
            }

            double x = slot switch { 0 => left, 1 => left + (width - w) / 2, _ => left + width - w };
            layout.Items.Add(new ImageItem { Pixels = pixels, Source = image, Artifact = "Header", X = x, Y = EdgeDistance, Width = w, Height = h });
        }
    }

    /// <summary>The footer's line: the title on the left, the page number on the right. Artifacts as well.</summary>
    private void FooterItems(PageLayout layout, int number, int count)
    {
        if (doc.Footer.IsEmpty)
        {
            return;
        }

        var style = sheet.Footer;
        var look = new Look(sheet.FontOf(style), style.Bold, style.Italic, style.Size, Rgb.Parse(style.Color, Rgb.Parse(StyleSheet.Muted)), null, null, null, "Footer");
        double left = sheet.MarginLeft * PointsPerMm, width = result.PageWidth - (sheet.MarginLeft + sheet.MarginRight) * PointsPerMm;
        double lineTop = result.PageHeight - EdgeDistance - FooterLine;
        double numberWidth = 0;

        void Add(List<Cluster> clusters, double x)
        {
            var line = LineOf(clusters, 0, clusters.Count, x, style.LineHeight);
            foreach (var piece in line.Pieces)
            {
                piece.Baseline = lineTop + line.Ascent;
                piece.Top = lineTop;
                piece.Bottom = lineTop + line.Height;
                layout.Items.Add(piece);
            }
        }

        List<Cluster>? pageClusters = null;
        if (doc.Footer.ShowPageNumbers)
        {
            pageClusters = [];
            Shape(PageLabel(doc.Language, number, count), look, pageClusters);
            numberWidth = pageClusters.Sum(c => c.Advance);
        }

        if (doc.Footer.ShowTitle && !string.IsNullOrWhiteSpace(doc.Title))
        {
            var title = new List<Cluster>();
            Shape(Collapse(doc.Title), look, title);
            double room = width - (numberWidth > 0 ? numberWidth + 18 : 0);
            if (title.Sum(c => c.Advance) > room)
            {
                var dots = new List<Cluster>();
                Shape("…", look, dots);
                double dotsWidth = dots.Sum(c => c.Advance), used = 0;
                int keep = 0;
                while (keep < title.Count && used + title[keep].Advance + dotsWidth <= room)
                {
                    used += title[keep++].Advance;
                }

                title.RemoveRange(keep, title.Count - keep);
                Trim(title);
                title.AddRange(dots);
            }

            Add(title, left);
        }

        if (pageClusters is { Count: > 0 })
        {
            Add(pageClusters, left + width - numberWidth);
        }
    }

    /// <summary>"Seite 1 von 3" in the document's language where the app knows the words, else "1 / 3".</summary>
    internal static string PageLabel(string language, int number, int count) =>
        string.Format(CultureInfo.InvariantCulture, PageFormat(language), number, count);

    /// <summary>How the footer writes the page number in a language, with x and y where the numbers go: "Seite x von y".</summary>
    public static string PageLabelPattern(string language) => string.Format(CultureInfo.InvariantCulture, PageFormat(language), "x", "y");

    private static string PageFormat(string language)
    {
        return (LanguageTag.IsValid(language) ? LanguageTag.Primary(language) : string.Empty) switch
        {
            "de" => "Seite {0} von {1}",
            "en" => "Page {0} of {1}",
            "fr" => "Page {0} sur {1}",
            "it" => "Pagina {0} di {1}",
            "es" => "Página {0} de {1}",
            "nl" => "Pagina {0} van {1}",
            _ => "{0} / {1}",
        };
    }
}
