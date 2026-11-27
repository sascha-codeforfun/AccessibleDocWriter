using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using AccessibleDocWriter.Editor;
using HueThemeKit;
using Model = AccessibleDocWriter.Core.Model;

namespace AccessibleDocWriter;

/// <summary>
/// The document's words that are not on the page: footnotes, alternative texts, link descriptions,
/// and its title, description and keywords. A screen reader speaks them like any other text, and
/// nobody sees them while writing. Here they are gathered, for finding (Ctrl+F with "Hidden
/// texts") and for the spelling list in the Check tab, each with a way to it.
/// </summary>
public partial class MainWindow
{
    /// <summary>
    /// One hidden text: what it says, where it is in words, the parts it is checked in (a footnote can
    /// hold a phrase in another language), how to show what it belongs to, and how to open it.
    /// </summary>
    private sealed record HiddenText(string Text, string Where, IReadOnlyList<(string Text, string Language)> Parts, Action Show, Action Open);

    private static string Short(string text) => text.Length <= 32 ? text : text[..30].TrimEnd() + "…";

    /// <summary>All hidden texts of the document as the page now has it, in the document's order.</summary>
    private List<HiddenText> HiddenTexts()
    {
        var list = new List<HiddenText>();
        string language = _doc.Language;

        void Property(string name, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                string text = value;
                list.Add(new HiddenText(text, "the document's " + name, [(text, language)], () => ShowProperty(text), () => ShowProperty(text)));
            }
        }

        Property("title", _doc.Title);
        Property("description", _doc.Description);
        Property("keywords", _doc.Keywords);

        foreach (var (slot, image) in _doc.Header.Slots())
        {
            if (!image.Decorative && !string.IsNullOrWhiteSpace(image.Alt))
            {
                int at = slot;
                string side = slot == 0 ? "left" : slot == 1 ? "centre" : "right";
                list.Add(new HiddenText(image.Alt!, "the alternative text of the header picture (" + side + ")", [(image.Alt!, language)],
                    () => SideTabs.SelectedIndex = 0, () => EditHeaderPicture(at)));
            }
        }

        for (int i = 0; i < _doc.Blocks.Count && i < _elements.Count; i++)
        {
            var block = _doc.Blocks[i];
            var element = _elements[i];
            if (block.Kind == Model.BlockKind.Image)
            {
                if (block.Image is { Decorative: false, Alt: { } alt } && !string.IsNullOrWhiteSpace(alt))
                {
                    list.Add(new HiddenText(alt, "a picture's alternative text", [(alt, language)], () => SelectWhole(element), () =>
                    {
                        SelectWhole(element);
                        OnPictureClick(this, new RoutedEventArgs());
                    }));
                }

                continue;
            }

            if (block.Kind == Model.BlockKind.Table && block.Table is { } table)
            {
                int index = i;
                foreach (var linked in table.Rows.SelectMany(row => row).SelectMany(cell => cell)
                             .Where(part => part.Link is not null && !string.IsNullOrWhiteSpace(part.LinkDescription))
                             .GroupBy(part => part.Link + "\n" + part.LinkDescription).Select(group => group.First()))
                {
                    list.Add(new HiddenText(linked.LinkDescription!, "the description of the link \"" + Short(linked.Text.Trim()) + "\" in a table", [(linked.LinkDescription!, language)],
                        () => GoToBlock(index), () => GoToBlock(index)));
                }

                continue;
            }

            if (element is not Paragraph paragraph)
            {
                continue;
            }

            string near = Short(block.PlainText.Trim());
            int note = 0;
            string? linkKey = null;
            foreach (var inline in block.Inlines)
            {
                if (inline.Note is { } text)
                {
                    int which = note++;
                    linkKey = null;
                    void ShowNote() => SelectNote(paragraph, which);
                    void OpenNote()
                    {
                        SelectNote(paragraph, which);
                        OnFootnoteClick(this, new RoutedEventArgs());
                    }

                    list.Add(new HiddenText(string.Concat(text.Select(t => t.Text)), "the footnote at \"" + near + "\"",
                        text.Where(t => t.Text.Length > 0).Select(t => (t.Text, string.IsNullOrEmpty(t.Language) ? language : t.Language!)).ToList(), ShowNote, OpenNote));
                    foreach (string description in text.Where(t => t.Link is not null && !string.IsNullOrWhiteSpace(t.LinkDescription)).Select(t => t.LinkDescription!).Distinct())
                    {
                        list.Add(new HiddenText(description, "the description of a link in the footnote at \"" + near + "\"", [(description, language)], ShowNote, OpenNote));
                    }

                    continue;
                }

                string? key = inline.Link is null || string.IsNullOrWhiteSpace(inline.LinkDescription) ? null : inline.Link + "\n" + inline.LinkDescription;
                if (key is not null && key != linkKey)
                {
                    string address = inline.Link!, description = inline.LinkDescription!;
                    list.Add(new HiddenText(description, "the description of the link \"" + Short(inline.Text.Trim()) + "\"", [(description, language)],
                        () => SelectLink(paragraph, address, description), () =>
                        {
                            if (SelectLink(paragraph, address, description))
                            {
                                OnLinkClick(this, new RoutedEventArgs());
                            }
                        }));
                }

                linkKey = key;
            }
        }

        return list;
    }

    // ── Ways to a hidden text ────────────────────────────────────────────────

    /// <summary>Shows the Document tab and puts the cursor into the field that holds a property's text.</summary>
    private void ShowProperty(string value)
    {
        SideTabs.SelectedIndex = 0;
        if (DocumentPanel.Children.OfType<TextBox>().FirstOrDefault(box => box.Text == value) is { } field)
        {
            field.Focus();
            field.SelectAll();
        }
    }

    /// <summary>Selects a whole element of the page (a picture) and brings it into view.</summary>
    private void SelectWhole(TextElement element)
    {
        try
        {
            TextEditor.Selection.Select(element.ContentStart, element.ContentEnd);
            element.BringIntoView();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            // The element left the page since the list was made: nothing to select.
        }
    }

    private static IEnumerable<System.Windows.Documents.Inline> Deep(InlineCollection inlines)
    {
        foreach (var inline in inlines)
        {
            yield return inline;
            if (inline is Span span)
            {
                foreach (var inner in Deep(span.Inlines))
                {
                    yield return inner;
                }
            }
        }
    }

    /// <summary>Selects a paragraph's footnote number, counted from 0; false when it is no longer there.</summary>
    private bool SelectNote(Paragraph paragraph, int which)
    {
        try
        {
            if (Deep(paragraph.Inlines).OfType<InlineUIContainer>().Where(mark => BlockMeta.GetNote(mark) is not null).Skip(which).FirstOrDefault() is not { } found)
            {
                return false;
            }

            TextEditor.Selection.Select(found.ElementStart, found.ElementEnd);
            paragraph.BringIntoView();
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Selects the text of a paragraph's link with an address and a description; false when it is no longer there.</summary>
    private bool SelectLink(Paragraph paragraph, string address, string description)
    {
        try
        {
            if (Deep(paragraph.Inlines).OfType<Hyperlink>().FirstOrDefault(link => BlockMeta.GetLinkAddress(link) == address && BlockMeta.GetLinkDescription(link) == description) is not { } found)
            {
                return false;
            }

            TextEditor.Selection.Select(found.ContentStart, found.ContentEnd);
            paragraph.BringIntoView();
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    // ── The spelling list ────────────────────────────────────────────────────

    private const int MostSpellingEntries = 300;

    /// <summary>How many characters around a word are shown with it in the spelling list.</summary>
    private const int Around = 26;

    /// <summary>One entry of the spelling list: the word between what stands before and after it, where that is, its language, and the way to it.</summary>
    private sealed record Misspelling(string Before, string Word, string After, string Where, string Language, Action Go, TextPointer? OnPage);

    private static string Tail(string text) => text.Length <= Around ? text : "…" + text[^Around..];

    private static string Head(string text) => text.Length <= Around ? text : text[..Around] + "…";

    /// <summary>
    /// Lists the words Windows' spell checking does not know: on the page, where the text box itself
    /// knows them, and in the hidden texts, which are put to Windows' spelling service. Each is shown
    /// among the words around it. A click goes to the word on the page, or opens the dialog its text is in.
    /// </summary>
    private void OnSpellClick(object sender, RoutedEventArgs e)
    {
        Recheck(); // the page as it is now
        var entries = new List<Misspelling>();

        // On the page.
        try
        {
            TextPointer? at = TextEditor.Document.ContentStart;
            for (int guard = 0; guard < 2000 && at is not null && entries.Count < MostSpellingEntries; guard++)
            {
                var error = TextEditor.GetNextSpellingErrorPosition(at, LogicalDirection.Forward);
                if (error is null || TextEditor.GetSpellingErrorRange(error) is not { } range)
                {
                    break;
                }

                TextPointer start = range.Start, end = range.End;
                string word = range.Text;
                if (word.Length > 0 && !SpellMenu.Ignored.Contains(word))
                {
                    string before = string.Empty, after = string.Empty;
                    if (start.Paragraph is { } paragraph)
                    {
                        before = new TextRange(paragraph.ContentStart, start).Text;
                        after = new TextRange(end, paragraph.ContentEnd).Text;
                    }

                    string language = (start.Parent as FrameworkContentElement)?.Language?.IetfLanguageTag is { Length: > 0 } tag ? tag : _doc.Language;
                    entries.Add(new Misspelling(Tail(before), word, Head(after), "in the text", language, () =>
                    {
                        try
                        {
                            TextEditor.Selection.Select(start, end);
                            var place = start.GetCharacterRect(LogicalDirection.Forward);
                            if (!place.IsEmpty && !double.IsNaN(place.Top) && !double.IsInfinity(place.Top))
                            {
                                ScrollPageTo(place.Top);
                            }

                            TextEditor.Focus();
                        }
                        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
                        {
                            Notice("That place has changed. Check the spelling again.");
                        }
                    }, start));
                }

                // On from behind this word; a word that would be found again is stepped over.
                at = end.CompareTo(at) > 0 ? end : at.GetNextContextPosition(LogicalDirection.Forward);
            }
        }
        catch (InvalidOperationException)
        {
            // The text changed under the search: what was found so far is shown.
        }

        // In the hidden texts.
        var unchecked_ = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hidden in HiddenTexts())
        {
            foreach (var (text, language) in hidden.Parts)
            {
                if (WindowsSpelling.Check(text, language) is not { } found)
                {
                    unchecked_.Add(language.Length == 0 ? "no language" : language);
                    continue;
                }

                foreach (var (start, length) in found)
                {
                    string word = text.Substring(start, length);
                    if (!SpellMenu.Ignored.Contains(word) && entries.Count < MostSpellingEntries)
                    {
                        entries.Add(new Misspelling(Tail(text[..start]), word, Head(text[(start + length)..]), "in " + hidden.Where, language, hidden.Open, null));
                    }
                }
            }
        }

        SpellList.Children.Clear();
        foreach (var entry in entries)
        {
            // The word among its neighbours, and under it where that is.
            var words = new TextBlock { TextWrapping = TextWrapping.Wrap };
            words.SetResourceReference(StyleProperty, "Text.Body");
            words.Inlines.Add(new Run(entry.Before));
            words.Inlines.Add(new Run(entry.Word) { FontWeight = FontWeights.Bold, TextDecorations = TextDecorations.Underline });
            words.Inlines.Add(new Run(entry.After));
            var where = new TextBlock { Text = entry.Where + " · " + entry.Language, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
            where.SetResourceReference(StyleProperty, "Text.Caption");
            var both = new StackPanel();
            both.Children.Add(words);
            both.Children.Add(where);

            var button = new Button { Content = both, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 8, 8, 8), Margin = new Thickness(0, 0, 0, 6), Height = double.NaN };
            button.SetResourceReference(StyleProperty, "Hue.Button.Ghost");
            System.Windows.Automation.AutomationProperties.SetName(button, entry.Word + ", " + entry.Where + ": " + entry.Before + entry.Word + entry.After);
            button.ToolTip = "Click to go there. Right click: ignore the word, or add it to your dictionary.";
            button.Click += (_, _) => entry.Go();

            // A name or a term that is right as it is can be accepted from the list.
            void Accept(bool keep)
            {
                if (keep && !WindowsSpelling.Add(entry.Word, entry.Language))
                {
                    HueMessage.Show(this, "The word was not added", "Windows did not take \"" + entry.Word + "\" into the word list for " + entry.Language + ". Use Ignore to leave it out of the list for now.");
                    return;
                }

                SpellMenu.Ignored.Add(entry.Word); // from now on the list leaves it out
                try
                {
                    if (entry.OnPage is { } place)
                    {
                        TextEditor.GetSpellingError(place)?.IgnoreAll(); // and the page stops underlining it
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
                {
                    // The place has changed since; the next check finds what is left.
                }

                foreach (var row in SpellList.Children.OfType<Button>().Where(b => string.Equals(b.Tag as string, entry.Word, StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    SpellList.Children.Remove(row);
                }
            }

            button.Tag = entry.Word;
            var ignore = new MenuItem { Header = "Ignore", ToolTip = "Leave this word out until the program is closed. Nothing is stored." };
            ignore.Click += (_, _) => Accept(keep: false);
            var add = new MenuItem { Header = "Add to dictionary", ToolTip = "Add the word to your word list in Windows (" + entry.Language + ")." };
            add.Click += (_, _) => Accept(keep: true);
            button.ContextMenu = new ContextMenu { Items = { ignore, add } };
            SpellList.Children.Add(button);
        }

        string summary = entries.Count == 0
            ? "No word that Windows' spell checking does not know."
            : (entries.Count == 1 ? "One word" : entries.Count + " words") + " Windows' spell checking does not know. Click one to go to it; right click to ignore it or add it to your dictionary. Checked as the document was when the button was pressed."
              + (entries.Count >= MostSpellingEntries ? " The list stops at " + MostSpellingEntries + "." : string.Empty);
        if (unchecked_.Count > 0)
        {
            summary += " Hidden texts in " + string.Join(", ", unchecked_) + " were not checked: Windows has no proofing tools for that language, or its spelling service did not answer.";
        }

        SpellSummary.Text = summary;
        SpellSummary.Visibility = Visibility.Visible;
    }
}
