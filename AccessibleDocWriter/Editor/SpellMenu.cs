using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using HueThemeKit;

namespace AccessibleDocWriter.Editor;

/// <summary>
/// The menu on a right click in the app's text boxes. On a word the spell checker underlined:
/// what it suggests, ignoring the word, adding it to the user's word list in Windows, and marking
/// it as another language (which is often the real reason it is underlined). Then cut, copy and
/// paste. The spell checking itself is Windows' own; the app brings no dictionary.
/// </summary>
internal static class SpellMenu
{
    private const int MostSuggestions = 6;

    /// <summary>Words ignored since the program started, so the spelling list leaves them out as the text boxes do.</summary>
    public static System.Collections.Generic.HashSet<string> Ignored { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Gives a text box the menu. <paramref name="documentLanguage"/> says which language unmarked
    /// text is in; <paramref name="changed"/> is called when a language mark was set from the menu.
    /// </summary>
    public static void Attach(RichTextBox box, Window owner, Func<string> documentLanguage, Action changed)
    {
        var menu = new ContextMenu();
        box.ContextMenu = menu;
        box.ContextMenuOpening += (_, e) =>
        {
            // By mouse: the word under it. By keyboard: the word the cursor is in.
            TextPointer? at = e.CursorLeft < 0 ? box.CaretPosition : box.GetPositionFromPoint(Mouse.GetPosition(box), true);
            Fill(menu, box, owner, at, documentLanguage, changed);
        };
    }

    private static void Fill(ContextMenu menu, RichTextBox box, Window owner, TextPointer? at, Func<string> documentLanguage, Action changed)
    {
        menu.Items.Clear();
        var error = at is null ? null : box.GetSpellingError(at);
        var range = error is null ? null : box.GetSpellingErrorRange(at);
        if (error is not null && range is not null)
        {
            string word = range.Text;
            var suggestions = error.Suggestions.Take(MostSuggestions).ToList();
            foreach (string suggestion in suggestions)
            {
                var item = new MenuItem { Header = suggestion.Replace("_", "__", StringComparison.Ordinal), FontWeight = FontWeights.SemiBold };
                item.Click += (_, _) => error.Correct(suggestion);
                menu.Items.Add(item);
            }

            if (suggestions.Count == 0)
            {
                menu.Items.Add(new MenuItem { Header = "No suggestions", IsEnabled = false });
            }

            menu.Items.Add(new Separator());

            var ignore = new MenuItem { Header = "Ignore", ToolTip = "Stop underlining this word until the program is closed. Nothing is stored." };
            ignore.Click += (_, _) =>
            {
                Ignored.Add(word);
                error.IgnoreAll();
            };
            menu.Items.Add(ignore);

            // The word's language is the language on the text it stands in: a marked phrase's, or the document's.
            string language = (at!.Parent as FrameworkContentElement)?.Language?.IetfLanguageTag is { Length: > 0 } tag ? tag : documentLanguage();
            var add = new MenuItem { Header = "Add to dictionary", ToolTip = "Add the word to your word list in Windows (" + language + "). Other programs that use Windows' spell checking know it too." };
            add.Click += (_, _) =>
            {
                if (WindowsSpelling.Add(word, language))
                {
                    error.IgnoreAll(); // the underline goes at once; from the next start on, Windows knows the word
                }
                else
                {
                    HueMessage.Show(owner, "The word was not added", "Windows did not take \"" + word + "\" into the word list for " + language + ". Use Ignore to stop it being underlined for now.");
                }
            };
            menu.Items.Add(add);

            var mark = new MenuItem { Header = "Mark as another language…", ToolTip = "A word from another language is underlined because it is checked in the document's language." };
            mark.Click += (_, _) =>
            {
                box.Selection.Select(range.Start, range.End);
                if (InlineMarks.Language(owner, box, documentLanguage()))
                {
                    changed();
                }
            };
            menu.Items.Add(mark);
            menu.Items.Add(new Separator());
        }

        menu.Items.Add(new MenuItem { Command = ApplicationCommands.Cut, CommandTarget = box });
        menu.Items.Add(new MenuItem { Command = ApplicationCommands.Copy, CommandTarget = box });
        menu.Items.Add(new MenuItem { Command = ApplicationCommands.Paste, CommandTarget = box });
    }

    /// <summary>
    /// Gives a plain text field (an alternative text, a description, a document property) the menu:
    /// suggestions, Ignore and Add to dictionary for an underlined word, then cut, copy and paste.
    /// <paramref name="language"/> says which language the field's text is in.
    /// </summary>
    public static void Attach(TextBox box, Func<string> language)
    {
        if (box.ContextMenu is { Tag: var mark } && ReferenceEquals(mark, FieldMenu))
        {
            return; // has it already
        }

        var menu = new ContextMenu { Tag = FieldMenu };
        box.ContextMenu = menu;
        box.ContextMenuOpening += (_, e) =>
        {
            menu.Items.Clear();
            int at = e.CursorLeft < 0 ? box.CaretIndex : box.GetCharacterIndexFromPoint(Mouse.GetPosition(box), true);
            var error = at < 0 ? null : box.GetSpellingError(at);
            if (error is not null)
            {
                int start = box.GetSpellingErrorStart(at), length = box.GetSpellingErrorLength(at);
                string word = start >= 0 && length > 0 && start + length <= box.Text.Length ? box.Text.Substring(start, length) : string.Empty;
                var suggestions = error.Suggestions.Take(MostSuggestions).ToList();
                foreach (string suggestion in suggestions)
                {
                    var item = new MenuItem { Header = suggestion.Replace("_", "__", StringComparison.Ordinal), FontWeight = FontWeights.SemiBold };
                    item.Click += (_, _) => error.Correct(suggestion);
                    menu.Items.Add(item);
                }

                if (suggestions.Count == 0)
                {
                    menu.Items.Add(new MenuItem { Header = "No suggestions", IsEnabled = false });
                }

                menu.Items.Add(new Separator());
                var ignore = new MenuItem { Header = "Ignore" };
                ignore.Click += (_, _) =>
                {
                    Ignored.Add(word);
                    error.IgnoreAll();
                };
                menu.Items.Add(ignore);

                string wordLanguage = language();
                var add = new MenuItem { Header = "Add to dictionary", IsEnabled = word.Length > 0, ToolTip = "Add the word to your word list in Windows (" + wordLanguage + ")." };
                add.Click += (_, _) =>
                {
                    if (WindowsSpelling.Add(word, wordLanguage))
                    {
                        error.IgnoreAll();
                    }
                    else if ((Window.GetWindow(box) ?? Application.Current?.MainWindow) is { } owner)
                    {
                        HueMessage.Show(owner, "The word was not added", "Windows did not take \"" + word + "\" into the word list for " + wordLanguage + ".");
                    }
                };
                menu.Items.Add(add);
                menu.Items.Add(new Separator());
            }

            menu.Items.Add(new MenuItem { Command = ApplicationCommands.Cut, CommandTarget = box });
            menu.Items.Add(new MenuItem { Command = ApplicationCommands.Copy, CommandTarget = box });
            menu.Items.Add(new MenuItem { Command = ApplicationCommands.Paste, CommandTarget = box });
        };
    }

    private static readonly object FieldMenu = new();
}
