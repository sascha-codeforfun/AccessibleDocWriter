using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using AccessibleDocWriter.Core.Fonts;
using AccessibleDocWriter.Core.Layout;
using AccessibleDocWriter.Editor;

namespace AccessibleDocWriter;

/// <summary>
/// The page being written, shown as the sheets of paper the PDF will have. The breaks are not
/// estimated from the screen: the layout that writes the PDF is run on the document, and it says
/// which block each page begins with. That block is then moved down on screen, by empty space
/// above it and nothing else, to the top of the next sheet, so every sheet is as tall as the
/// paper and a gap lies between two sheets. The text itself is never split or changed.
/// A block never straddles two pages (the layout moves it whole), so this is all there is to
/// do; only a block taller than a whole page is broken, and there a dashed line marks the place.
/// </summary>
public partial class MainWindow
{
    /// <summary>The dark gap between two sheets, in the page's unit.</summary>
    private const double SheetGap = 28;

    /// <summary>Counts the layout runs, so sheets worked out for an older state of the text are not drawn over a newer one.</summary>
    private int _pagesRun;

    /// <summary>How tall all sheets and the gaps between them are together; the page is never shorter.</summary>
    private double _sheetsHeight;

    /// <summary>Works out the pages of the document as it is now; the sheets are drawn once the screen has laid the text out.</summary>
    private void UpdatePages()
    {
        int run = ++_pagesRun;
        List<PageStart> starts = [];
        LayoutResult? pages = null;
        ShowPageNumberLabel();
        if (_fontsReady)
        {
            try
            {
                var layout = LayoutEngine.Run(_doc, FontLibrary.System);
                PagesText.Text = layout.Pages.Count == 1 ? "1 page" : layout.Pages.Count + " pages";
                starts = layout.PageStarts.ToList();
                pages = layout;
                ShowColumnWidths(layout);
            }
            catch (Exception ex) when (ex is LayoutException or FormatException or InvalidOperationException or ArgumentException or IOException)
            {
                // A font that is not installed, a picture that cannot be read: the Check tab says which. One sheet, no count.
                PagesText.Text = string.Empty;
            }
        }
        else
        {
            PagesText.Text = string.Empty;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (run == _pagesRun)
            {
                DrawSheets(starts, pages);
            }
        }));
    }

    /// <summary>
    /// The empty space above a block that moves it to the top of its sheet; 0 for a block that starts
    /// no page. It is the block's own space above its content, or, for a picture, space at the end of
    /// the paragraph before it: a selected picture is coloured as a whole box, space included, and a
    /// stretch of colour across the gap between two sheets is not what was selected.
    /// </summary>
    private double GapAbove(int index) =>
        (_elements[index] is Block block ? block.Padding.Top : 0)
        + (index > 0 && _elements[index - 1] is Paragraph before ? before.Padding.Bottom : 0);

    /// <summary>True when the gap above a block is kept at the end of the paragraph before it.</summary>
    private bool GapBefore(int index) => index > 0 && _elements[index] is BlockUIContainer or Table && _elements[index - 1] is Paragraph;

    /// <summary>
    /// Where a block's first line (or a character inside it) is on the page, from the page's top; null
    /// while the screen has not laid it out.
    /// </summary>
    private double? TopOf(TextElement element, int offset)
    {
        try
        {
            if (element is BlockUIContainer { Child: UIElement child })
            {
                return child.TranslatePoint(new Point(0, 0), TextEditor).Y;
            }

            var place = PositionAt(element, offset).GetCharacterRect(LogicalDirection.Forward);
            return place.IsEmpty || double.IsNaN(place.Top) || double.IsInfinity(place.Top) ? null : place.Top;
        }
        catch (InvalidOperationException)
        {
            return null; // the element left the page since the layout ran; the next run places it
        }
    }

    private void DrawSheets(List<PageStart> starts, LayoutResult? pages)
    {
        double sheet = _doc.Styles.PageHeightPt * DipPerPoint;
        double marginTop = TextEditor.Padding.Top;

        // Pass 1: where every sheet begins, and how much space each page's first block needs above it.
        // Positions are measured with the gaps that are on the page now; taking those out gives where a
        // block would stand with no gaps at all, and from there the new gaps follow one after the other.
        var gaps = new double[_elements.Count];
        var bands = new List<(double Top, int Page)>();
        var inside = new List<(double Y, int Page)>();
        double gapsNow = 0, gapsNew = 0, sheetTop = 0;
        int next = 0;
        for (int index = 0; index < _elements.Count; index++)
        {
            gapsNow += GapAbove(index);
            for (; next < starts.Count && starts[next].Block == index; next++)
            {
                var start = starts[next];
                if (TopOf(_elements[index], start.Offset) is not { } measured)
                {
                    return; // not laid out yet; the next run draws the sheets
                }

                double natural = measured - gapsNow;
                if (start.Offset > 0)
                {
                    // A block taller than a page: no space can be opened inside it, so a line marks the break.
                    inside.Add((natural + gapsNew + gaps[index], start.Page));
                    continue;
                }

                // The sheet before this one ends at the paper's height, or where its text ends should the
                // screen have needed more room than the PDF: no text is ever hidden under the gap.
                double textEnds = natural + gapsNew;
                double sheetBottom = Math.Max(sheetTop + sheet, textEnds);
                bands.Add((sheetBottom, start.Page));
                sheetTop = sheetBottom + SheetGap;
                gaps[index] = sheetTop + marginTop - textEnds;
            }

            gapsNew += gaps[index];
        }

        // Pass 2: put the gaps on the page. These are the app's own changes, not the person's.
        _loading = true;
        try
        {
            for (int index = 0; index < _elements.Count; index++)
            {
                if (_elements[index] is not Block block)
                {
                    continue;
                }

                // Above the block itself, unless it is a picture after a paragraph; below it, when a picture follows that starts a page.
                double above = GapBefore(index) ? 0 : gaps[index];
                double below = block is Paragraph && index + 1 < _elements.Count && GapBefore(index + 1) ? gaps[index + 1] : 0;
                if (block is not Paragraph)
                {
                    below = block.Padding.Bottom; // only a paragraph carries the next block's gap
                }

                if (Math.Abs(block.Padding.Top - above) > 0.25 || Math.Abs(block.Padding.Bottom - below) > 0.25)
                {
                    block.Padding = new Thickness(block.Padding.Left, above, block.Padding.Right, below);
                }
            }

            _sheetsHeight = sheetTop + sheet;
            if (Math.Abs(TextEditor.MinHeight - _sheetsHeight) > 0.25)
            {
                TextEditor.MinHeight = _sheetsHeight; // the last sheet is a whole sheet too
            }
        }
        finally
        {
            _loading = false;
        }

        // Pass 3: the gaps between the sheets, in the window's own background, and the page each sheet is.
        PageMarks.Children.Clear();
        double width = Math.Max(0, TextEditor.ActualWidth);
        foreach (var (top, page) in bands)
        {
            var band = new Rectangle { Width = width, Height = SheetGap };
            band.SetResourceReference(Shape.FillProperty, "Brush.Base");
            Canvas.SetTop(band, top);
            PageMarks.Children.Add(band);

            var label = new TextBlock { Text = "Page " + (page + 1) };
            label.SetResourceReference(StyleProperty, "Text.Caption");
            Canvas.SetRight(label, 10);
            Canvas.SetTop(label, top + 6);
            PageMarks.Children.Add(label);
        }

        // The header's pictures and the footer's line on every sheet, where the PDF has them. They are
        // drawn over the page and are no part of its text: nothing here can be clicked into or typed in.
        if (pages is not null)
        {
            DrawFurniture(pages, 0, 0);
            foreach (var (top, page) in bands)
            {
                DrawFurniture(pages, page, top + SheetGap);
            }
        }

        foreach (var (y, page) in inside)
        {
            double at = Math.Max(0, y - 3);
            PageMarks.Children.Add(new Line
            {
                X1 = 0,
                X2 = width,
                Y1 = at,
                Y2 = at,
                Stroke = Paper.PageBreak,
                StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 6, 4 },
                SnapsToDevicePixels = true,
            });
            var label = new TextBlock
            {
                Text = "Page " + (page + 1),
                FontSize = 11,
                Foreground = Paper.PageBreakLabel,
                Background = Paper.Page,
                Padding = new Thickness(6, 0, 6, 0),
            };
            Canvas.SetRight(label, 10);
            Canvas.SetTop(label, Math.Max(0, at - 8));
            PageMarks.Children.Add(label);
        }

        // Which language each marked phrase is in, as a small tag at its start. Measured after the
        // sheets' gaps are in place, so a tag sits where its phrase now is.
        TextEditor.UpdateLayout();
        LanguageTags.Draw(TextEditor, PageMarks);

        // What is looked for is looked for again in the text as it is now, and highlighted where it now stands.
        if (FindOpen)
        {
            Search(keepPlace: true);
        }
    }

    /// <summary>How strongly header and footer are drawn on screen: a little fainter than the text, so they read as page furniture.</summary>
    private const double FurnitureOpacity = 0.8;

    /// <summary>
    /// Draws on a sheet what its page has beside the text typed there: the header's pictures, the
    /// footer's line, and the footnotes with the line above them. All from the layout the PDF is
    /// written from, and none of it can be clicked into: it is changed where it is made.
    /// </summary>
    private void DrawFurniture(LayoutResult pages, int page, double sheetTop)
    {
        if (page < 0 || page >= pages.Pages.Count)
        {
            return;
        }

        foreach (var item in pages.Pages[page].Items)
        {
            switch (item)
            {
                case ImageItem picture when picture.Artifact is "Header" or "Footer":
                    if (FurniturePicture(picture.Source.Data) is { } source)
                    {
                        var image = new Image
                        {
                            Source = source,
                            Width = picture.Width * DipPerPoint,
                            Height = picture.Height * DipPerPoint,
                            Stretch = Stretch.Fill,
                            Opacity = FurnitureOpacity,
                        };
                        Canvas.SetLeft(image, picture.X * DipPerPoint);
                        Canvas.SetTop(image, sheetTop + picture.Y * DipPerPoint);
                        PageMarks.Children.Add(image);
                    }

                    break;
                case RuleItem rule:
                    var line = new System.Windows.Shapes.Rectangle
                    {
                        Width = rule.Width * DipPerPoint,
                        Height = Math.Max(1, rule.Thickness * DipPerPoint),
                        Fill = Paper.Text(rule.Color.ToString()),
                        Opacity = FurnitureOpacity,
                    };
                    Canvas.SetLeft(line, rule.X * DipPerPoint);
                    Canvas.SetTop(line, sheetTop + rule.Y * DipPerPoint);
                    PageMarks.Children.Add(line);
                    break;
                case TextItem text when text.Texts.Count > 0 && (text.InNote || text.Artifact is "Header" or "Footer"):
                    // Set by its baseline, as the PDF sets it, so a raised number sits where it belongs.
                    var family = Paper.Font(text.Face.Family);
                    double size = text.Size * DipPerPoint;
                    var words = new TextBlock
                    {
                        Text = string.Concat(text.Texts),
                        FontFamily = family,
                        FontSize = size,
                        FontWeight = text.Face.Bold || text.FakeBold ? FontWeights.Bold : FontWeights.Normal,
                        FontStyle = text.Face.Italic || text.FakeItalic ? FontStyles.Italic : FontStyles.Normal,
                        Foreground = text.LinkUri is null ? Paper.Text(text.Color.ToString()) : Paper.Link(text.Color.ToString()),
                        Opacity = FurnitureOpacity,
                    };
                    Canvas.SetLeft(words, text.X * DipPerPoint);
                    Canvas.SetTop(words, sheetTop + (text.Baseline * DipPerPoint) - (family.Baseline * size));
                    PageMarks.Children.Add(words);
                    break;
            }
        }
    }

    /// <summary>A header picture as the screen draws it; the same object for the same file, so a redraw decodes nothing.</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], ImageSource> _furniture = new();

    private ImageSource? FurniturePicture(byte[] data)
    {
        if (_furniture.TryGetValue(data, out var known))
        {
            return known;
        }

        var made = FlowBridge.Bitmap(data);
        if (made is not null)
        {
            _furniture.Add(data, made);
        }

        return made;
    }

    /// <summary>The place in a block's text that a character offset names; a picture's own start for a picture.</summary>
    private static TextPointer PositionAt(TextElement element, int offset)
    {
        if (element is Table table)
        {
            return FlowBridge.RowStart(table, offset); // in a table a page begins with a row
        }

        if (element is not Paragraph paragraph)
        {
            return element.ContentStart;
        }

        int remaining = offset;
        return Find(paragraph.Inlines, ref remaining) ?? paragraph.ContentStart;
    }

    /// <summary>Walks the runs as the document model reads them (a line break counts as one character) until the offset is used up.</summary>
    private static TextPointer? Find(InlineCollection inlines, ref int remaining)
    {
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case Run run when run.Text.Length > 0:
                    if (remaining <= run.Text.Length)
                    {
                        return run.ContentStart.GetPositionAtOffset(remaining) ?? run.ContentStart;
                    }

                    remaining -= run.Text.Length;
                    break;
                case LineBreak lineBreak:
                    if (remaining == 0)
                    {
                        return lineBreak.ElementStart;
                    }

                    remaining--;
                    break;
                case Span span:
                    if (Find(span.Inlines, ref remaining) is { } found)
                    {
                        return found;
                    }

                    break;
            }
        }

        return null;
    }
}
