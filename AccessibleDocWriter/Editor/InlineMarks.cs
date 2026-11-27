using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using AccessibleDocWriter.Core.Checks;
using AccessibleDocWriter.Dialogs;
using HueThemeKit;
using Model = AccessibleDocWriter.Core.Model;

namespace AccessibleDocWriter.Editor;

/// <summary>
/// Links and language marks on selected text, for any text box that holds the app's kind of text:
/// the page, and the text of a footnote in its dialog.
/// </summary>
internal static class InlineMarks
{
    /// <summary>The nearest element of a kind around a position in the text, or null.</summary>
    public static T? Enclosing<T>(TextPointer position, Func<T, bool>? which = null)
        where T : TextElement
    {
        for (DependencyObject? at = position.Parent; at is not null; at = (at as FrameworkContentElement)?.Parent)
        {
            if (at is T found && (which is null || which(found)))
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    /// The element of a kind that a selection means: one around its start or its end, or one that
    /// begins or ends inside it. Selecting a whole link leaves the selection's ends just outside the
    /// link, so looking around the ends alone would miss it.
    /// </summary>
    public static T? Meant<T>(TextRange selection, Func<T, bool>? which = null)
        where T : TextElement
    {
        if ((Enclosing(selection.Start, which) ?? Enclosing(selection.End, which)) is { } around)
        {
            return around;
        }

        bool Fits(DependencyObject? candidate, out T? found)
        {
            found = candidate as T;
            return found is not null && (which is null || which(found));
        }

        // Right before the start, or right after the end: the cursor at a link's edge means that link.
        if (Fits(selection.Start.GetAdjacentElement(LogicalDirection.Backward), out var before) && selection.Start.GetPointerContext(LogicalDirection.Backward) == TextPointerContext.ElementEnd)
        {
            return before;
        }

        TextPointer? at = selection.Start;
        for (int step = 0; step < 4000 && at is not null && at.CompareTo(selection.End) <= 0; step++)
        {
            if (at.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.ElementStart && Fits(at.GetAdjacentElement(LogicalDirection.Forward), out var inside))
            {
                return inside;
            }

            at = at.GetNextContextPosition(LogicalDirection.Forward);
        }

        return null;
    }

    /// <summary>Takes a span away and leaves what was inside it in its place.</summary>
    public static void Unwrap(Span span)
    {
        var siblings = span.SiblingInlines;
        if (siblings is null)
        {
            return;
        }

        foreach (var child in span.Inlines.ToList())
        {
            span.Inlines.Remove(child);
            siblings.InsertBefore(span, child);
        }

        siblings.Remove(span);
    }

    /// <summary>True when the selection has text and stays inside one paragraph; else says what is needed.</summary>
    private static bool SelectionInOneParagraph(Window owner, RichTextBox box, string what)
    {
        var selection = box.Selection;
        if (selection.IsEmpty || string.IsNullOrWhiteSpace(selection.Text))
        {
            HueMessage.Show(owner, "Select the text first", "Select the words that " + what + ", then choose this again.");
            return false;
        }

        if (selection.Start.Paragraph is null || !ReferenceEquals(selection.Start.Paragraph, selection.End.Paragraph))
        {
            HueMessage.Show(owner, "The selection spans more than one block", "Select text inside one paragraph, heading or list item.");
            return false;
        }

        return true;
    }

    /// <summary>Makes the selection a link, or edits or removes the link at the cursor. True when the text changed.</summary>
    public static bool Link(Window owner, RichTextBox box)
    {
        var selection = box.Selection;
        var existing = Meant<Hyperlink>(selection);
        if (existing is null && !SelectionInOneParagraph(owner, box, "are to be the link"))
        {
            return false;
        }

        // Text that already is an address or an e-mail address is offered as the link's address.
        string address = existing is not null ? BlockMeta.GetLinkAddress(existing) ?? string.Empty
            : Links.TryNormalize(selection.Text.Trim(), out var typed) ? typed : string.Empty;
        string description = existing is not null ? BlockMeta.GetLinkDescription(existing) ?? string.Empty : string.Empty;

        switch (Ask.Link(owner, ref address, ref description, existing is not null))
        {
            case EditResult.Apply:
                if (existing is null)
                {
                    try
                    {
                        existing = new Hyperlink(selection.Start, selection.End);
                    }
                    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                    {
                        HueMessage.Show(owner, "The link could not be made here", "The selection cuts through another link, a language mark or a footnote's number. Select text that lies wholly inside or outside it.");
                        return false;
                    }
                }

                BlockMeta.SetLinkAddress(existing, address);
                BlockMeta.SetLinkDescription(existing, description.Length == 0 ? null : description);
                return true;
            case EditResult.Remove when existing is not null:
                Unwrap(existing);
                return true;
            default:
                return false;
        }
    }

    /// <summary>Marks the selection as another language, or edits or removes the mark at the cursor. True when the text changed.</summary>
    public static bool Language(Window owner, RichTextBox box, string documentLanguage)
    {
        var selection = box.Selection;
        static bool Marked(Span span) => span is not Hyperlink && BlockMeta.GetLanguage(span) is not null;
        var existing = Meant<Span>(selection, Marked);
        if (existing is null && !SelectionInOneParagraph(owner, box, "are in another language"))
        {
            return false;
        }

        string tag = existing is not null ? BlockMeta.GetLanguage(existing) ?? string.Empty
            : Model.LanguageTag.IsValid(documentLanguage) && Model.LanguageTag.Primary(documentLanguage) == "en" ? "de-DE" : "en-GB";
        switch (Ask.Language(owner, ref tag, existing is not null))
        {
            case EditResult.Apply:
                if (existing is null)
                {
                    try
                    {
                        existing = new Span(selection.Start, selection.End);
                    }
                    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                    {
                        HueMessage.Show(owner, "The mark could not be made here", "The selection cuts through a link, another language mark or a footnote's number. Select text that lies wholly inside or outside it.");
                        return false;
                    }
                }

                BlockMeta.SetLanguage(existing, tag);
                return true;
            case EditResult.Remove when existing is not null:
                Unwrap(existing);
                return true;
            default:
                return false;
        }
    }

    /// <summary>Pasting into the app's text boxes brings plain text only: no fonts, colours or sizes from elsewhere.</summary>
    public static void PlainPaste(object sender, DataObjectPastingEventArgs e)
    {
        if (e.SourceDataObject.GetDataPresent(DataFormats.UnicodeText, true))
        {
            e.FormatToApply = DataFormats.UnicodeText;
        }
        else
        {
            e.CancelCommand();
        }
    }
}
