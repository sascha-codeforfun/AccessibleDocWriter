using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AccessibleDocWriter.Core.Model;
using Block = System.Windows.Documents.Block;
using Model = AccessibleDocWriter.Core.Model;

namespace AccessibleDocWriter.Editor;

/// <summary>
/// Between the app's document model and the page being edited (a WPF flow document):
/// <see cref="Load"/> builds the page from a document, <see cref="Read"/> reads the blocks back,
/// and <see cref="Restyle"/> gives every element the look its kind has in the style sheet.
/// Lists are WPF's own list elements, so Enter, Tab and Backspace behave in them as people expect.
/// </summary>
internal static partial class FlowBridge
{
    private const double DipPerPoint = 96.0 / 72.0;
    private const double DipPerMm = 96.0 / 25.4;

    // ── Model to page ────────────────────────────────────────────────────────

    public static void Load(FlowDocument flow, Model.Document doc)
    {
        flow.Blocks.Clear();
        var lists = new List<(System.Windows.Documents.List List, bool Ordered, ListItem? Last)>();
        foreach (var block in doc.Blocks)
        {
            if (block.Kind == BlockKind.Image)
            {
                lists.Clear();
                if (block.Image is { Data.Length: > 0 } image)
                {
                    flow.Blocks.Add(ImageBlock(image));
                }

                continue;
            }

            if (block.Kind == BlockKind.Table)
            {
                lists.Clear();
                if (block.Table is { } table && !block.IsEmpty)
                {
                    flow.Blocks.Add(TableBlock(table));
                }

                continue;
            }

            var paragraph = new Paragraph();
            foreach (var inline in Inlines(block))
            {
                paragraph.Inlines.Add(inline);
            }

            if (!block.IsListItem)
            {
                lists.Clear();
                BlockMeta.SetKind(paragraph, block.Kind);
                BlockMeta.SetLevel(paragraph, block.Kind == BlockKind.Heading ? Math.Clamp(block.Level, 1, 6) : 1);
                flow.Blocks.Add(paragraph);
                continue;
            }

            bool ordered = block.Kind == BlockKind.NumberItem;
            int level = Math.Clamp(block.Level, 1, Math.Min(3, lists.Count + 1));
            if (lists.Count > level)
            {
                lists.RemoveRange(level, lists.Count - level);
            }

            if (lists.Count == level && lists[^1].Ordered != ordered)
            {
                lists.RemoveAt(lists.Count - 1);
            }

            while (lists.Count < level)
            {
                var list = new System.Windows.Documents.List { MarkerStyle = ordered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc };
                if (lists.Count == 0 || lists[^1].Last is null)
                {
                    flow.Blocks.Add(list);
                }
                else
                {
                    lists[^1].Last!.Blocks.Add(list);
                }

                lists.Add((list, ordered, null));
            }

            var item = new ListItem(paragraph);
            lists[^1].List.ListItems.Add(item);
            lists[^1] = (lists[^1].List, lists[^1].Ordered, item);
        }

        if (flow.Blocks.Count == 0)
        {
            flow.Blocks.Add(new Paragraph());
        }

        RoomAroundTables(flow);
    }

    /// <summary>A block's runs as page elements: a link around its runs, a language mark around its run.</summary>
    private static List<System.Windows.Documents.Inline> Inlines(Model.Block block) => Inlines(block.Inlines);

    /// <summary>
    /// A footnote's place in the text: its number, small and raised, as one thing that cannot be typed
    /// into. The note's text stays on it. Backspace removes it whole, and with it the note. Given a
    /// position, it is put there.
    /// </summary>
    public static InlineUIContainer NoteMark(List<Model.Inline> note, TextPointer? at = null)
    {
        var number = new TextBlock { Text = "0" };
        var mark = at is null ? new InlineUIContainer(number) : new InlineUIContainer(number, at);
        mark.BaselineAlignment = BaselineAlignment.Superscript;
        BlockMeta.SetNote(mark, note);
        return mark;
    }

    /// <summary>Fills a paragraph with a run of text in the app's looks: for a footnote's text in its dialog.</summary>
    public static void LoadInlines(Paragraph paragraph, List<Model.Inline> inlines)
    {
        paragraph.Inlines.Clear();
        paragraph.Inlines.AddRange(Inlines(inlines));
    }

    /// <summary>Reads a document's paragraphs as one run of text (a space between them), without footnotes: a footnote's text.</summary>
    public static List<Model.Inline> ReadInlines(FlowDocument flow, TextStyle style)
    {
        var block = new Model.Block();
        foreach (var (paragraph, _) in Paragraphs(flow.Blocks))
        {
            if (block.Inlines.Count > 0)
            {
                block.Inlines.Add(new Model.Inline(" "));
            }

            ReadInlines(paragraph.Inlines, block, style, null, null, null);
        }

        var text = Model.Inline.Tidy(block.Inlines, notes: false);
        if (text.Count > 0)
        {
            text[0].Text = text[0].Text.TrimStart();
            text[^1].Text = text[^1].Text.TrimEnd();
        }

        return Model.Inline.Tidy(text, notes: false);
    }

    private static List<System.Windows.Documents.Inline> Inlines(List<Model.Inline> inlines)
    {
        var result = new List<System.Windows.Documents.Inline>();
        Hyperlink? link = null;
        string? linkKey = null;
        foreach (var inline in inlines)
        {
            if (inline.Note is { } note)
            {
                // The number stands on its own, outside a link around it.
                link = null;
                linkKey = null;
                result.Add(NoteMark(note));
                continue;
            }

            if (inline.Text.Length == 0)
            {
                continue;
            }

            System.Windows.Documents.Inline element = new Run(inline.Text);
            if (inline.Strong)
            {
                element.FontWeight = FontWeights.Bold;
            }

            if (inline.Emphasis)
            {
                element.FontStyle = FontStyles.Italic;
            }

            if (inline.Language is not null)
            {
                var span = new Span(element);
                BlockMeta.SetLanguage(span, inline.Language);
                element = span;
            }

            string? key = inline.Link is null ? null : inline.Link + "\n" + inline.LinkDescription;
            if (key != linkKey)
            {
                linkKey = key;
                link = null;
                if (inline.Link is not null)
                {
                    link = new Hyperlink();
                    BlockMeta.SetLinkAddress(link, inline.Link);
                    BlockMeta.SetLinkDescription(link, inline.LinkDescription);
                    result.Add(link);
                }
            }

            if (link is not null)
            {
                link.Inlines.Add(element);
            }
            else
            {
                result.Add(element);
            }
        }

        return result;
    }

    /// <summary>A picture as a block of the page. The picture's data stays on the element.</summary>
    public static BlockUIContainer ImageBlock(DocImage image)
    {
        FrameworkElement child;
        var bitmap = Bitmap(image.Data);
        if (bitmap is not null)
        {
            child = new Image { Source = bitmap, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left };
        }
        else
        {
            child = new TextBlock { Text = "[Picture that cannot be shown]", Foreground = Paper.Ink };
        }

        var frame = new Border { Child = child, HorizontalAlignment = HorizontalAlignment.Left, BorderBrush = Paper.Undescribed };
        var container = new BlockUIContainer(frame);
        BlockMeta.SetImage(container, image);
        return container;
    }

    public static BitmapSource? Bitmap(byte[] data)
    {
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = new MemoryStream(data);
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is NotSupportedException or FormatException or IOException or InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    // ── Page to model ────────────────────────────────────────────────────────

    /// <summary>
    /// The page's blocks in reading order. <paramref name="elements"/> receives, for every block, the
    /// page element it came from, so a check's finding can be shown where it is.
    /// </summary>
    public static List<Model.Block> Read(FlowDocument flow, StyleSheet sheet, List<TextElement> elements)
    {
        var blocks = new List<Model.Block>();
        elements.Clear();
        ReadBlocks(flow.Blocks, 0, false, sheet, blocks, elements);
        return blocks;
    }

    private static void ReadBlocks(BlockCollection source, int depth, bool ordered, StyleSheet sheet, List<Model.Block> blocks, List<TextElement> elements)
    {
        foreach (var element in source)
        {
            switch (element)
            {
                case Paragraph paragraph:
                {
                    var block = new Model.Block();
                    if (depth > 0)
                    {
                        block.Kind = ordered ? BlockKind.NumberItem : BlockKind.BulletItem;
                        block.Level = Math.Min(depth, 3);
                    }
                    else
                    {
                        block.Kind = BlockMeta.GetKind(paragraph);
                        block.Level = block.Kind == BlockKind.Heading ? Math.Clamp(BlockMeta.GetLevel(paragraph), 1, 6) : 1;
                    }

                    var style = sheet.For(block.Kind, block.Level);
                    ReadInlines(paragraph.Inlines, block, style, null, null, null);
                    block.Tidy();
                    blocks.Add(block);
                    elements.Add(paragraph);
                    break;
                }

                case System.Windows.Documents.List list:
                    foreach (var item in list.ListItems)
                    {
                        ReadBlocks(item.Blocks, depth + 1, IsOrdered(list), sheet, blocks, elements);
                    }

                    break;
                case BlockUIContainer container when BlockMeta.GetImage(container) is { } image:
                    blocks.Add(new Model.Block { Kind = BlockKind.Image, Image = image });
                    elements.Add(container);
                    break;
                case Table table when BlockMeta.GetTable(table) is not null:
                    blocks.Add(new Model.Block { Kind = BlockKind.Table, Table = ReadTable(table, sheet) });
                    elements.Add(table);
                    break;
                case Section section:
                    ReadBlocks(section.Blocks, depth, ordered, sheet, blocks, elements);
                    break;
            }
        }
    }

    private static void ReadInlines(InlineCollection inlines, Model.Block block, TextStyle style, string? language, string? link, string? description)
    {
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case Run run when run.Text.Length > 0:
                    block.Inlines.Add(new Model.Inline(run.Text)
                    {
                        // Strong and emphasis are what stands out from the block's own style.
                        Strong = !style.Bold && run.FontWeight.ToOpenTypeWeight() >= 600,
                        Emphasis = !style.Italic && run.FontStyle != FontStyles.Normal,
                        Language = language,
                        Link = link,
                        LinkDescription = link is null ? null : description,
                    });
                    break;
                case LineBreak:
                    block.Inlines.Add(new Model.Inline(" ") { Language = language, Link = link, LinkDescription = link is null ? null : description });
                    break;
                case InlineUIContainer mark when BlockMeta.GetNote(mark) is { } note:
                    block.Inlines.Add(new Model.Inline { Note = note });
                    break;
                case Hyperlink hyperlink:
                    string? address = BlockMeta.GetLinkAddress(hyperlink) ?? hyperlink.NavigateUri?.OriginalString;
                    ReadInlines(hyperlink.Inlines, block, style, language, string.IsNullOrWhiteSpace(address) ? link : address,
                        string.IsNullOrWhiteSpace(address) ? description : BlockMeta.GetLinkDescription(hyperlink));
                    break;
                case Span span:
                    ReadInlines(span.Inlines, block, style, BlockMeta.GetLanguage(span) ?? language, link, description);
                    break;
            }
        }
    }

    // ── Structure helpers ────────────────────────────────────────────────────

    public static bool IsOrdered(System.Windows.Documents.List list) =>
        list.MarkerStyle is TextMarkerStyle.Decimal or TextMarkerStyle.LowerLatin or TextMarkerStyle.UpperLatin or TextMarkerStyle.LowerRoman or TextMarkerStyle.UpperRoman;

    /// <summary>The list a paragraph is an item of, or null.</summary>
    public static System.Windows.Documents.List? ListOf(Paragraph? paragraph) => (paragraph?.Parent as ListItem)?.Parent as System.Windows.Documents.List;

    /// <summary>How many lists a paragraph is nested in: 0 outside a list.</summary>
    public static int Depth(TextElement? element)
    {
        int depth = 0;
        for (DependencyObject? at = element; at is not null; at = (at as FrameworkContentElement)?.Parent)
        {
            if (at is System.Windows.Documents.List)
            {
                depth++;
            }
        }

        return depth;
    }

    /// <summary>Every paragraph of the page in reading order, with its list depth.</summary>
    public static IEnumerable<(Paragraph Paragraph, int Depth)> Paragraphs(BlockCollection blocks, int depth = 0)
    {
        foreach (var block in blocks.ToList())
        {
            switch (block)
            {
                case Paragraph paragraph:
                    yield return (paragraph, depth);
                    break;
                case System.Windows.Documents.List list:
                    foreach (var item in list.ListItems.ToList())
                    {
                        foreach (var inner in Paragraphs(item.Blocks, depth + 1))
                        {
                            yield return inner;
                        }
                    }

                    break;
                case Section section:
                    foreach (var inner in Paragraphs(section.Blocks, depth))
                    {
                        yield return inner;
                    }

                    break;
                case Table table:
                    // A table's caption and cells, row by row: text like any other for finding, language tags and marks.
                    foreach (var cell in table.RowGroups.SelectMany(g => g.Rows).SelectMany(r => r.Cells).ToList())
                    {
                        foreach (var inner in Paragraphs(cell.Blocks, depth))
                        {
                            yield return inner;
                        }
                    }

                    break;
            }
        }
    }

    // ── The look ─────────────────────────────────────────────────────────────

    private static void Set(DependencyObject target, DependencyProperty property, object? value)
    {
        if (!Equals(target.GetValue(property), value))
        {
            target.SetValue(property, value);
        }
    }

    /// <summary>
    /// Gives every element of the page the look its kind has in the style sheet. A value is only
    /// written where it differs, so restyling an unchanged page changes nothing.
    /// </summary>
    public static void Restyle(FlowDocument flow, StyleSheet sheet, double contentWidth, string? language = null)
    {
        // Spell checking goes by the language on the text itself. WPF starts every element as en-US and
        // the text box stamps typed text with the keyboard's language, so the document's language is
        // put on the page's content here, and a marked phrase gets the language it is marked with.
        noteNumber = 0;
        pageLanguage = Language(language);
        if (pageLanguage is not null)
        {
            Set(flow, FrameworkContentElement.LanguageProperty, pageLanguage);
        }


        Set(flow, FlowDocument.FontFamilyProperty, Paper.Font(sheet.Font));
        Set(flow, FlowDocument.FontSizeProperty, sheet.Paragraph.Size * DipPerPoint);
        Set(flow, FlowDocument.ForegroundProperty, Paper.Text(sheet.Paragraph.Color));
        Set(flow, FlowDocument.PagePaddingProperty, new Thickness(0));
        Set(flow, FlowDocument.TextAlignmentProperty, TextAlignment.Left);
        Set(flow, FlowDocument.IsHyphenationEnabledProperty, false);

        // The PDF sets every character as its own glyph, without kerning or ligatures. The page does the
        // same, so a line breaks on screen where it breaks in the PDF and a sheet holds what its page holds.
        Set(flow, Typography.KerningProperty, false);
        Set(flow, Typography.StandardLigaturesProperty, false);
        Set(flow, Typography.ContextualLigaturesProperty, false);
        RestyleBlocks(flow.Blocks, sheet, 0, contentWidth);
    }

    /// <summary>The number of the last footnote met while a restyle runs: the notes are counted through the document.</summary>
    private static int noteNumber;

    /// <summary>A footnote's number is this much of the text's size, as in the PDF.</summary>
    private const double NoteNumberSize = 0.62;

    /// <summary>
    /// The looks of a footnote's text in its dialog: the document's language on the text (the text box
    /// stamps typed text with the keyboard's), a marked phrase in its own language and colours, a link
    /// in the link colour. The same as on the page, without the page's block styles.
    /// </summary>
    public static void RestyleNote(FlowDocument flow, StyleSheet sheet, string? language)
    {
        pageLanguage = Language(language);
        if (pageLanguage is not null)
        {
            Set(flow, FrameworkContentElement.LanguageProperty, pageLanguage);
        }

        foreach (var (paragraph, _) in Paragraphs(flow.Blocks).ToList())
        {
            if (pageLanguage is not null && paragraph.ReadLocalValue(FrameworkContentElement.LanguageProperty) != DependencyProperty.UnsetValue)
            {
                paragraph.ClearValue(FrameworkContentElement.LanguageProperty);
            }

            RestyleInlines(paragraph.Inlines, sheet);
        }
    }

    /// <summary>The document's language while a restyle runs; null when it is not a language Windows knows.</summary>
    private static XmlLanguage? pageLanguage;

    private static XmlLanguage? Language(string? tag)
    {
        if (!LanguageTag.IsValid(tag))
        {
            return null;
        }

        try
        {
            return XmlLanguage.GetLanguage(tag!);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static void RestyleBlocks(BlockCollection blocks, StyleSheet sheet, int depth, double contentWidth)
    {
        foreach (var block in blocks.ToList())
        {
            switch (block)
            {
                case Paragraph paragraph:
                {
                    var kind = depth > 0 ? BlockKind.BulletItem : BlockMeta.GetKind(paragraph);
                    var style = sheet.For(kind, BlockMeta.GetLevel(paragraph));
                    double left = kind == BlockKind.Definition ? sheet.DefinitionIndent * DipPerPoint : 0;
                    Text(paragraph, style, sheet, new Thickness(left, style.SpaceBefore * DipPerPoint, 0, style.SpaceAfter * DipPerPoint));
                    if (pageLanguage is not null)
                    {
                        Set(paragraph, FrameworkContentElement.LanguageProperty, pageLanguage);
                    }

                    Set(paragraph, Block.TextAlignmentProperty, TextAlignment.Left);
                    Set(paragraph, Paragraph.TextIndentProperty, 0.0);
                    RestyleInlines(paragraph.Inlines, sheet);
                    break;
                }

                case System.Windows.Documents.List list:
                {
                    int level = Math.Min(depth + 1, 3);
                    var marker = IsOrdered(list)
                        ? sheet.NumberAt(level) switch
                        {
                            NumberMark.LowerLatin => TextMarkerStyle.LowerLatin,
                            NumberMark.UpperLatin => TextMarkerStyle.UpperLatin,
                            NumberMark.LowerRoman => TextMarkerStyle.LowerRoman,
                            NumberMark.UpperRoman => TextMarkerStyle.UpperRoman,
                            _ => TextMarkerStyle.Decimal,
                        }
                        : sheet.BulletAt(level) switch
                        {
                            BulletMark.Circle => TextMarkerStyle.Circle,
                            BulletMark.Square => TextMarkerStyle.Square,
                            _ => TextMarkerStyle.Disc,
                        };
                    Set(list, System.Windows.Documents.List.MarkerStyleProperty, marker);
                    Set(list, Block.MarginProperty, new Thickness(0));
                    Set(list, Block.PaddingProperty, new Thickness(sheet.ListIndent * DipPerPoint, 0, 0, 0));
                    Set(list, System.Windows.Documents.List.MarkerOffsetProperty, 6.0);
                    Text(list, sheet.ListItem, sheet, new Thickness(0));
                    foreach (var item in list.ListItems.ToList())
                    {
                        Set(item, ListItem.MarginProperty, new Thickness(0));
                        Set(item, ListItem.PaddingProperty, new Thickness(0));
                        RestyleBlocks(item.Blocks, sheet, depth + 1, contentWidth - sheet.ListIndent * DipPerPoint);
                    }

                    break;
                }

                case BlockUIContainer container when BlockMeta.GetImage(container) is { } image:
                {
                    Set(container, Block.MarginProperty, new Thickness(0, sheet.Paragraph.SpaceBefore * DipPerPoint, 0, sheet.Paragraph.SpaceAfter * DipPerPoint));
                    if (container.Child is Border frame)
                    {
                        // A picture nobody described yet is framed, so it can be found on the page.
                        Set(frame, Border.BorderThicknessProperty, new Thickness(image.IsDescribed ? 0 : 3));

                        // For a screen reader the picture is what its alternative text says, as it will be in the files.
                        string spoken = image.Decorative ? "Decorative picture"
                            : string.IsNullOrWhiteSpace(image.Alt) ? "Picture without alternative text"
                            : "Picture: " + image.Alt!.Trim();
                        if (frame.Child is FrameworkElement shown)
                        {
                            Set(shown, System.Windows.Automation.AutomationProperties.NameProperty, spoken);
                        }

                        if (frame.Child is Image picture && picture.Source is BitmapSource bitmap)
                        {
                            double width = image.WidthMm is > 0 ? image.WidthMm.Value * DipPerMm : bitmap.PixelWidth;
                            Set(picture, FrameworkElement.WidthProperty, Math.Max(8, Math.Min(width, contentWidth - 8)));
                        }
                    }

                    break;
                }

                case Table table when BlockMeta.GetTable(table) is { } meta:
                    RestyleTable(table, meta, sheet, contentWidth);
                    break;

                case Section section:
                    RestyleBlocks(section.Blocks, sheet, depth, contentWidth);
                    break;
            }
        }
    }

    private static void Text(TextElement element, TextStyle style, StyleSheet sheet, Thickness margin)
    {
        double size = style.Size * DipPerPoint;
        Set(element, TextElement.FontFamilyProperty, Paper.Font(sheet.FontOf(style)));
        Set(element, TextElement.FontSizeProperty, size);
        Set(element, TextElement.FontWeightProperty, style.Bold ? FontWeights.Bold : FontWeights.Normal);
        Set(element, TextElement.FontStyleProperty, style.Italic ? FontStyles.Italic : FontStyles.Normal);
        Set(element, TextElement.ForegroundProperty, Paper.Text(style.Color));
        Set(element, Block.LineHeightProperty, size * style.LineHeight);
        if (element is Paragraph)
        {
            Set(element, Block.MarginProperty, margin);
        }
    }

    private static void RestyleInlines(InlineCollection inlines, StyleSheet sheet)
    {
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case InlineUIContainer mark when BlockMeta.GetNote(mark) is not null && mark.Child is TextBlock number:
                    // The number is the note's place in the document, counted anew each time.
                    Set(number, TextBlock.TextProperty, (++noteNumber).ToString(System.Globalization.CultureInfo.InvariantCulture));

                    // For a screen reader the number is the footnote it stands for, with what the note says.
                    Set(number, System.Windows.Automation.AutomationProperties.NameProperty,
                        "Footnote " + noteNumber.ToString(System.Globalization.CultureInfo.InvariantCulture) + ": " +
                        string.Concat(BlockMeta.GetNote(mark)!.Select(part => part.Text)));
                    Set(number, TextBlock.FontSizeProperty, Math.Max(6, mark.FontSize * NoteNumberSize));
                    Set(number, TextBlock.FontFamilyProperty, mark.FontFamily);
                    Set(number, TextBlock.ForegroundProperty, mark.Foreground);
                    Set(mark, System.Windows.Documents.Inline.BaselineAlignmentProperty, BaselineAlignment.Superscript);
                    break;
                case Hyperlink link:
                    Set(link, TextElement.ForegroundProperty, Paper.Link(sheet.LinkColor));
                    RestyleInlines(link.Inlines, sheet);
                    break;
                case Span span:
                    Set(span, TextElement.BackgroundProperty, BlockMeta.GetLanguage(span) is null ? null : Paper.LanguageMark);
                    Set(span, System.Windows.Documents.Inline.TextDecorationsProperty, BlockMeta.GetLanguage(span) is null ? null : Paper.LanguageUnderline);
                    if (Language(BlockMeta.GetLanguage(span)) is { } marked)
                    {
                        Set(span, FrameworkContentElement.LanguageProperty, marked);
                    }
                    else if (span.ReadLocalValue(FrameworkContentElement.LanguageProperty) != DependencyProperty.UnsetValue)
                    {
                        span.ClearValue(FrameworkContentElement.LanguageProperty);
                    }

                    RestyleInlines(span.Inlines, sheet);
                    break;
                case Run run when pageLanguage is not null && run.ReadLocalValue(FrameworkContentElement.LanguageProperty) != DependencyProperty.UnsetValue:
                    // A language the text box stamped on typed text: the text takes its paragraph's or its mark's instead.
                    run.ClearValue(FrameworkContentElement.LanguageProperty);
                    break;
            }
        }
    }
}
