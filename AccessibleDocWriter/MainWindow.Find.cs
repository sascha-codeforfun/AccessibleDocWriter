using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Shapes;
using AccessibleDocWriter.Editor;

namespace AccessibleDocWriter;

/// <summary>
/// Finding words on the page (Ctrl+F). Every match is highlighted, the current one more strongly;
/// Enter and F3 go on, with Shift back. The highlights are drawn over the page and are no part of
/// its text, so looking for something never changes the document. Finding only: nothing is replaced.
/// </summary>
public partial class MainWindow
{
    /// <summary>What marks a shape on the page as a find highlight, so they can be taken away without touching anything else.</summary>
    private static readonly object FindMark = new();

    /// <summary>
    /// A match: a place in a paragraph of the page (which stays right while the text around it is
    /// restyled), or, with "Hidden texts" on, a text that is not on the page.
    /// </summary>
    private readonly record struct Hit(Paragraph? Paragraph, int Offset, int Length, HiddenText? Hidden);

    private readonly List<Hit> _matches = [];

    private int _match = -1;

    private bool FindOpen => FindBar.Visibility == Visibility.Visible;

    private void OpenFind()
    {
        FindBar.Visibility = Visibility.Visible;

        // A word or phrase that is selected is what is looked for.
        string selected = TextEditor.Selection.Text;
        if (selected.Length is > 0 and <= 200 && selected.IndexOfAny(['\r', '\n']) < 0)
        {
            FindBox.Text = selected;
        }

        FindBox.Focus();
        FindBox.SelectAll();
        Search(keepPlace: false);
    }

    private void CloseFind()
    {
        if (!FindOpen)
        {
            return;
        }

        FindBar.Visibility = Visibility.Collapsed;
        var place = _match >= 0 && _match < _matches.Count ? Ends(_matches[_match]) : null;
        _matches.Clear();
        _match = -1;
        DrawFind();
        TextEditor.Focus();
        if (place is { } ends)
        {
            TextEditor.Selection.Select(ends.Start, ends.End); // the cursor goes on where the search stopped
        }
    }

    private void OnFindTextChanged(object sender, TextChangedEventArgs e) => Search(keepPlace: false);

    private void OnFindKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Step(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CloseFind();
            e.Handled = true;
        }
    }

    private void OnFindNextClick(object sender, RoutedEventArgs e) => Step(1);

    private void OnFindPreviousClick(object sender, RoutedEventArgs e) => Step(-1);

    private void OnFindCloseClick(object sender, RoutedEventArgs e) => CloseFind();

    /// <summary>The text of a paragraph as the places in it are counted: runs as they are, a line break as one character, a footnote's number as none.</summary>
    private static void TextOf(InlineCollection inlines, StringBuilder text)
    {
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case Run run:
                    text.Append(run.Text);
                    break;
                case LineBreak:
                    text.Append(' ');
                    break;
                case Span span:
                    TextOf(span.Inlines, text);
                    break;
            }
        }
    }

    /// <summary>Looks for the find box's text in every paragraph of the page, upper and lower case alike, and shows what it found.</summary>
    private void Search(bool keepPlace)
    {
        int before = _match;
        _matches.Clear();
        string term = FindOpen ? FindBox.Text : string.Empty;
        if (term.Length > 0)
        {
            var text = new StringBuilder();
            foreach (var (paragraph, _) in FlowBridge.Paragraphs(TextEditor.Document.Blocks))
            {
                text.Clear();
                TextOf(paragraph.Inlines, text);
                string whole = text.ToString();
                for (int at = whole.IndexOf(term, StringComparison.OrdinalIgnoreCase); at >= 0; at = whole.IndexOf(term, at + term.Length, StringComparison.OrdinalIgnoreCase))
                {
                    _matches.Add(new Hit(paragraph, at, term.Length, null));
                    if (at + term.Length >= whole.Length)
                    {
                        break;
                    }
                }
            }
        }

        // What is not on the page, when that is asked for: after the page's matches, in the document's order.
        if (term.Length > 0 && FindHidden.IsChecked == true)
        {
            foreach (var hidden in HiddenTexts())
            {
                for (int at = hidden.Text.IndexOf(term, StringComparison.OrdinalIgnoreCase); at >= 0 && at + term.Length <= hidden.Text.Length;
                     at = at + term.Length >= hidden.Text.Length ? -1 : hidden.Text.IndexOf(term, at + term.Length, StringComparison.OrdinalIgnoreCase))
                {
                    _matches.Add(new Hit(null, at, term.Length, hidden));
                }
            }
        }

        _match = _matches.Count == 0 ? -1 : keepPlace ? Math.Clamp(before, 0, _matches.Count - 1) : 0;
        ShowCount();
        DrawFind();
        if (!keepPlace)
        {
            ShowMatch();
        }
    }

    private void Step(int by)
    {
        if (_matches.Count == 0)
        {
            return;
        }

        _match = ((_match + by) % _matches.Count + _matches.Count) % _matches.Count; // round and round
        ShowCount();
        DrawFind();
        ShowMatch();
    }

    /// <summary>Which match the search is at, of how many; for one that is not on the page, where its text is.</summary>
    private void ShowCount()
    {
        var hidden = _match >= 0 && _match < _matches.Count ? _matches[_match].Hidden : null;
        FindCount.Text = FindBox.Text.Length == 0 ? string.Empty
            : _matches.Count == 0 ? "No matches"
            : (_match + 1) + " of " + _matches.Count + (hidden is null ? string.Empty : " · in " + hidden.Where);
        FindCount.ToolTip = hidden is null ? null : "In " + hidden.Where + ": " + hidden.Text;
        FindOpenButton.Visibility = hidden is null ? Visibility.Collapsed : Visibility.Visible;
        Announce("find", FindCount.Text);
    }

    private void OnFindHiddenChanged(object sender, RoutedEventArgs e) => Search(keepPlace: false);

    /// <summary>Opens the dialog the current match's text is in: the picture's, the link's, the footnote's.</summary>
    private void OnFindOpenClick(object sender, RoutedEventArgs e)
    {
        if (_match >= 0 && _match < _matches.Count && _matches[_match].Hidden is { } hidden)
        {
            hidden.Open();
        }
    }

    /// <summary>Where a match begins and ends in the text; null when it is not on the page, or its paragraph has left it.</summary>
    private static (TextPointer Start, TextPointer End)? Ends(Hit match)
    {
        if (match.Paragraph is null)
        {
            return null;
        }

        try
        {
            return (PositionAt(match.Paragraph, match.Offset), PositionAt(match.Paragraph, match.Offset + match.Length));
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>The boxes a match covers on the page: one, or one per character when it runs over a line's end.</summary>
    private static List<Rect> Boxes(Hit match)
    {
        var boxes = new List<Rect>();
        if (match.Paragraph is not { } paragraph)
        {
            return boxes; // not on the page: nothing to colour
        }

        static bool Usable(Rect r) => !r.IsEmpty && !double.IsNaN(r.Top) && !double.IsInfinity(r.Top) && !double.IsNaN(r.Left) && !double.IsInfinity(r.Left);
        void Add(int from, int to)
        {
            Rect a, b;
            try
            {
                a = PositionAt(paragraph, from).GetCharacterRect(LogicalDirection.Forward);
                b = PositionAt(paragraph, to).GetCharacterRect(LogicalDirection.Backward);
            }
            catch (InvalidOperationException)
            {
                return;
            }

            if (!Usable(a) || !Usable(b))
            {
                return;
            }

            if (Math.Abs(a.Top - b.Top) < 2 && b.Left > a.Left)
            {
                boxes.Add(new Rect(a.Left, Math.Min(a.Top, b.Top), b.Left - a.Left, Math.Max(a.Height, b.Height)));
            }
            else if (to - from > 1)
            {
                for (int i = from; i < to; i++)
                {
                    Add(i, i + 1);
                }
            }
        }

        Add(match.Offset, match.Offset + match.Length);
        return boxes;
    }

    /// <summary>Draws the highlights of all matches over the page, in place of those drawn before.</summary>
    private void DrawFind()
    {
        for (int i = PageMarks.Children.Count - 1; i >= 0; i--)
        {
            if (PageMarks.Children[i] is FrameworkElement { Tag: var tag } && ReferenceEquals(tag, FindMark))
            {
                PageMarks.Children.RemoveAt(i);
            }
        }

        for (int i = 0; i < _matches.Count; i++)
        {
            bool current = i == _match;
            foreach (var box in Boxes(_matches[i]))
            {
                var mark = new Rectangle
                {
                    Tag = FindMark,
                    Width = box.Width,
                    Height = box.Height,
                    Fill = current ? Paper.FindCurrent : Paper.FindMatch,
                    Stroke = current ? Paper.FindCurrentEdge : null,
                    StrokeThickness = current ? 1.5 : 0,
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(mark, box.Left);
                Canvas.SetTop(mark, box.Top);
                PageMarks.Children.Add(mark);
            }
        }
    }

    /// <summary>Scrolls the current match into view when it is not.</summary>
    private void ShowMatch()
    {
        if (_match >= 0 && _match < _matches.Count && _matches[_match].Hidden is { } hidden)
        {
            hidden.Show(); // what the text belongs to is selected on the page: the picture, the link, the footnote's number
            return;
        }

        if (_match < 0 || _match >= _matches.Count || Boxes(_matches[_match]) is not { Count: > 0 } boxes)
        {
            return;
        }

        ScrollPageTo(boxes[0].Top);
    }

    /// <summary>Scrolls the page so that a place on it (counted from the page's top, in its own unit) is in view; does nothing when it is.</summary>
    private void ScrollPageTo(double top)
    {
        double y = TextEditor.TranslatePoint(new Point(0, top), PageScroll).Y;
        if (y < 40 || y > PageScroll.ViewportHeight - 80)
        {
            PageScroll.ScrollToVerticalOffset(Math.Max(0, PageScroll.VerticalOffset + y - (PageScroll.ViewportHeight / 3)));
        }
    }

    // ── Zoom by keys and wheel ───────────────────────────────────────────────

    /// <summary>Changes the page's zoom by steps of ten per cent, within what the slider allows; the slider and the number follow.</summary>
    private void ZoomBy(int steps) =>
        ZoomSlider.Value = Math.Clamp((Math.Round(ZoomSlider.Value / 10) + steps) * 10, ZoomSlider.Minimum, ZoomSlider.Maximum);

    /// <summary>With Ctrl held, the wheel zooms the page; without, it scrolls as ever.</summary>
    private void OnPageMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            ZoomBy(e.Delta > 0 ? 1 : -1);
            e.Handled = true;
        }
    }
}
