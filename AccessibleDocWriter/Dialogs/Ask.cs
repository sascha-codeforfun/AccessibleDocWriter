using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using AccessibleDocWriter.Core.Checks;
using AccessibleDocWriter.Core.Docx;
using AccessibleDocWriter.Core.Model;
using AccessibleDocWriter.Editor;
using HueThemeKit;

namespace AccessibleDocWriter.Dialogs;

/// <summary>What a dialog that edits one thing ended with.</summary>
internal enum EditResult
{
    Cancel,
    Apply,
    Remove,
}

/// <summary>What the Table dialog is given and gives back.</summary>
internal sealed class TableChoice
{
    public int Columns { get; set; } = 3;

    /// <summary>Rows, the header row included.</summary>
    public int Rows { get; set; } = 3;

    public string Caption { get; set; } = string.Empty;

    public bool HeaderColumn { get; set; }

    public TableWidth Width { get; set; } = TableWidth.FitFull;

    /// <summary>For a table that exists, with the cursor in a cell: the cell's column (from 1) and how that column's text is set.</summary>
    public int Column { get; set; }

    public CellAlign Align { get; set; }

    /// <summary>What to do to rows and columns: "", "row-below", "row-above", "row-remove", "column-right", "column-left", "column-remove".</summary>
    public string Change { get; set; } = string.Empty;
}

/// <summary>The app's small dialogs: a link, a language mark, a picture, a table, the settings, the account of an import.</summary>
internal static class Ask
{
    /// <summary>The language the document is written in: what a text field for its words is spell-checked in.</summary>
    public static string TextLanguage { get; set; } = string.Empty;

    /// <summary>
    /// Turns on spell checking for a field that holds the document's words (an alternative text, a
    /// description), in the document's language. A typo there is heard by whoever uses a screen reader.
    /// </summary>
    public static T Spelled<T>(T box)
        where T : System.Windows.Controls.Primitives.TextBoxBase
    {
        try
        {
            if (LanguageTag.IsValid(TextLanguage))
            {
                box.Language = System.Windows.Markup.XmlLanguage.GetLanguage(TextLanguage);
            }

            SpellCheck.SetIsEnabled(box, true);
            if (box is TextBox field)
            {
                SpellMenu.Attach(field, () => TextLanguage);
            }
        }
        catch (ArgumentException)
        {
            // Not a language Windows knows: the field is left unchecked.
        }

        return box;
    }

    /// <summary>A link's address and description. Remove is offered when the link exists already.</summary>
    public static EditResult Link(Window owner, ref string address, ref string description, bool exists)
    {
        var dialog = new FormDialog(owner, exists ? "Edit link" : "Add link");
        var addressBox = dialog.Add("Address (https://…, or an e-mail address)", new TextBox { Text = address });
        var descriptionBox = dialog.Add("Description (optional): what the link is, for someone who hears it out of context", Spelled(new TextBox
        {
            Text = description, AcceptsReturn = false, TextWrapping = TextWrapping.Wrap, MinLines = 2, MaxLines = 4, // a description is a sentence
        }));
        dialog.AddText("Without a description the link's own words are used. Link text such as \"here\" says nothing on its own.", "Text.Caption");

        dialog.AddCancel();
        if (exists)
        {
            dialog.AddButton("Remove link", null, "remove");
        }

        dialog.AddButton(exists ? "Apply" : "Add link", "Hue.Button.Primary", "apply", isDefault: true, validate: () =>
        {
            if (Links.TryNormalize(addressBox.Text, out _))
            {
                return true;
            }

            HueMessage.Show(dialog.Window, "The address is not valid", "Enter a web address (https://example.org) or an e-mail address (name@example.org).");
            return false;
        });

        string? result = dialog.Show(addressBox);
        if (result == "apply" && Links.TryNormalize(addressBox.Text, out var normalized))
        {
            address = normalized;
            description = descriptionBox.Text.Trim();
            return EditResult.Apply;
        }

        return result == "remove" ? EditResult.Remove : EditResult.Cancel;
    }

    /// <summary>The language of a marked phrase.</summary>
    public static EditResult Language(Window owner, ref string tag, bool exists)
    {
        var dialog = new FormDialog(owner, exists ? "Edit language mark" : "Mark as another language");
        dialog.AddText("A screen reader switches its pronunciation for a marked phrase. Mark words and phrases in a language other than the document's.");
        var box = dialog.Add("Language (a tag such as en-GB, fr-FR or la)", LanguageBox(tag));

        dialog.AddCancel();
        if (exists)
        {
            dialog.AddButton("Remove mark", null, "remove");
        }

        dialog.AddButton(exists ? "Apply" : "Mark", "Hue.Button.Primary", "apply", isDefault: true, validate: () =>
        {
            if (LanguageTag.IsValid(TagOf(box)))
            {
                return true;
            }

            HueMessage.Show(dialog.Window, "That is not a language tag", "Use a language code, optionally with a region: en, en-GB, fr-FR, la.");
            return false;
        });

        string? result = dialog.Show(box);
        if (result == "apply")
        {
            tag = TagOf(box);
            return EditResult.Apply;
        }

        return result == "remove" ? EditResult.Remove : EditResult.Cancel;
    }

    /// <summary>
    /// A footnote's text: one paragraph, with strong, emphasis, links and language marks, written in a
    /// small page of its own. Remove is offered when the note exists already.
    /// </summary>
    public static EditResult Footnote(Window owner, ref List<Inline> text, StyleSheet sheet, string documentLanguage, bool exists)
    {
        var dialog = new FormDialog(owner, exists ? "Edit footnote" : "Add footnote", 620);
        dialog.AddText("The note stands at the bottom of the page its number is on. A screen reader reads it after the paragraph the number is in. Use it to explain a term or an abbreviation.");

        var style = sheet.Footnote;
        var paragraph = new System.Windows.Documents.Paragraph { Margin = new Thickness(0) };
        FlowBridge.LoadInlines(paragraph, text);
        var flow = new System.Windows.Documents.FlowDocument(paragraph)
        {
            PagePadding = new Thickness(10, 18, 10, 10), // room above the first line for a language tag
            FontFamily = Paper.Font(sheet.FontOf(style)),
            FontSize = Math.Max(style.Size, 11) * 96.0 / 72.0, // a little larger than on the page: this is for writing
            Foreground = Paper.Ink,
            TextAlignment = TextAlignment.Left,
        };
        var box = new RichTextBox
        {
            Document = flow,
            Height = 130,
            AcceptsReturn = false,
            AcceptsTab = false,
            AllowDrop = false,
            Background = Paper.Page,
            Foreground = Paper.Ink,
            CaretBrush = Paper.Ink,
            BorderThickness = new Thickness(1),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        box.SetResourceReference(Control.BorderBrushProperty, "Brush.Line");
        SpellCheck.SetIsEnabled(box, true);
        try
        {
            if (LanguageTag.IsValid(documentLanguage))
            {
                box.Language = System.Windows.Markup.XmlLanguage.GetLanguage(documentLanguage);
                flow.Language = box.Language;
            }
        }
        catch (ArgumentException)
        {
            // Not a language Windows knows: the text is checked as the system's language.
        }

        DataObject.AddPastingHandler(box, InlineMarks.PlainPaste);

        // The note's text looks and is spell-checked as on the page: the document's language on the text,
        // a marked phrase in its own language with its colour and its tag, a link in the link colour.
        // Done after every change, once the change itself is through.
        var tags = new SilentCanvas { IsHitTestVisible = false, ClipToBounds = true };
        bool pending = false;
        void Tint()
        {
            if (pending)
            {
                return;
            }

            pending = true;
            box.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
            {
                pending = false;
                FlowBridge.RestyleNote(flow, sheet, documentLanguage);
                box.UpdateLayout();
                LanguageTags.Draw(box, tags);
            }));
        }

        box.TextChanged += (_, _) => Tint();
        box.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => LanguageTags.Draw(box, tags)));
        box.Loaded += (_, _) => Tint();
        SpellMenu.Attach(box, dialog.Window, () => documentLanguage, Tint);

        // Looks the app's text does not have are not offered here either: underline, alignment, sizes.
        box.PreviewKeyDown += (_, e) =>
        {
            var keys = System.Windows.Input.Keyboard.Modifiers;
            if ((keys & System.Windows.Input.ModifierKeys.Control) != 0
                && e.Key is System.Windows.Input.Key.U or System.Windows.Input.Key.R or System.Windows.Input.Key.J or System.Windows.Input.Key.E
                    or System.Windows.Input.Key.L or System.Windows.Input.Key.D1 or System.Windows.Input.Key.D2 or System.Windows.Input.Key.D5
                    or System.Windows.Input.Key.OemOpenBrackets or System.Windows.Input.Key.OemCloseBrackets or System.Windows.Input.Key.OemPlus)
            {
                e.Handled = true;
            }
        };

        // The same marks as on the page, on the text selected here.
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 6) };
        void Command(string label, string tip, Action run)
        {
            var button = new Button { Content = label, ToolTip = tip, Margin = new Thickness(bar.Children.Count == 0 ? 0 : 8, 0, 0, 0), Focusable = false };
            button.Click += (_, _) =>
            {
                run();
                box.Focus();
            };
            bar.Children.Add(button);
        }

        Command("Strong", "Make the selected text strong (Ctrl+B)", () => System.Windows.Documents.EditingCommands.ToggleBold.Execute(null, box));
        Command("Emphasis", "Emphasise the selected text (Ctrl+I)", () => System.Windows.Documents.EditingCommands.ToggleItalic.Execute(null, box));
        Command("Link", "Make the selected text a link, or edit the link at the cursor", () =>
        {
            InlineMarks.Link(dialog.Window, box);
            Tint();
        });
        Command("Language", "Mark the selected text as another language, or edit the mark at the cursor", () =>
        {
            InlineMarks.Language(dialog.Window, box, documentLanguage);
            Tint();
        });
        dialog.AddElement(bar);
        System.Windows.Automation.AutomationProperties.SetName(box, "Footnote text");
        var field = new Grid();
        field.Children.Add(box);
        field.Children.Add(tags);
        dialog.AddElement(field);

        List<Inline> Read() => FlowBridge.ReadInlines(flow, style);
        dialog.AddCancel();
        if (exists)
        {
            dialog.AddButton("Remove footnote", null, "remove");
        }

        dialog.AddButton(exists ? "Apply" : "Add footnote", "Hue.Button.Primary", "apply", isDefault: true, validate: () =>
        {
            if (Read().Any(i => !string.IsNullOrWhiteSpace(i.Text)))
            {
                return true;
            }

            HueMessage.Show(dialog.Window, "The footnote is empty", "Write the note's text, or cancel.");
            return false;
        });

        string? result = dialog.Show(box);
        if (result == "apply")
        {
            text = Read();
            return EditResult.Apply;
        }

        return result == "remove" ? EditResult.Remove : EditResult.Cancel;
    }

    /// <summary>An editable list of the common languages; what is typed counts.</summary>
    public static ComboBox LanguageBox(string current)
    {
        var box = new ComboBox { IsEditable = true };
        foreach (var (tag, name) in LanguageTag.Common)
        {
            box.Items.Add(tag + "  " + name);
        }

        box.Text = current;
        return box;
    }

    /// <summary>The tag in a language box: the first word of its text.</summary>
    public static string TagOf(ComboBox box) => (box.Text ?? string.Empty).Trim().Split(' ')[0];

    /// <summary>
    /// A picture's alternative text or decorative mark and, in the text, its width. A header picture
    /// has no width of its own: all three share the height set in the style sheet.
    /// </summary>
    public static EditResult Picture(Window owner, DocImage image, bool inHeader, bool exists)
    {
        var dialog = new FormDialog(owner, inHeader ? "Header picture" : "Picture");
        if (FlowPreview(image) is { } preview)
        {
            dialog.AddElement(preview);
        }

        var altBox = dialog.Add("Alternative text: what the picture shows, for someone who cannot see it", Spelled(new TextBox
        {
            Text = image.Alt ?? string.Empty, AcceptsReturn = false, TextWrapping = TextWrapping.Wrap, MinLines = 2, MaxLines = 4,
        }));
        var decorative = new CheckBox { Content = "Decorative: the picture carries no information", IsChecked = image.Decorative, Margin = new Thickness(0, 12, 0, 0) };
        dialog.AddElement(decorative);
        void Sync() => altBox.IsEnabled = decorative.IsChecked != true;
        decorative.Checked += (_, _) => Sync();
        decorative.Unchecked += (_, _) => Sync();
        Sync();

        TextBox? widthBox = null;
        if (inHeader)
        {
            dialog.AddText("In the PDF a header is page furniture and is not read aloud, so a logo that carries information (a name) should also be named in the title or the text. " +
                           "In the Word file the header picture keeps its alternative text.", "Text.Caption");
        }
        else
        {
            widthBox = dialog.Add("Width in millimetres (empty: the picture's own size, at most the text's width)",
                new TextBox { Text = image.WidthMm is > 0 ? image.WidthMm.Value.ToString("0.#", CultureInfo.CurrentCulture) : string.Empty, Width = 120, HorizontalAlignment = HorizontalAlignment.Left });
        }

        dialog.AddCancel();
        if (exists)
        {
            dialog.AddButton("Remove picture", null, "remove");
        }

        double? width = null;
        dialog.AddButton("Apply", "Hue.Button.Primary", "apply", isDefault: true, validate: () =>
        {
            width = null;
            if (widthBox is not null && widthBox.Text.Trim().Length > 0)
            {
                if (!TryNumber(widthBox.Text, out double mm) || mm < 3 || mm > 400)
                {
                    HueMessage.Show(dialog.Window, "The width is not a number", "Enter the width in millimetres, for example 80, or leave the field empty.");
                    return false;
                }

                width = mm;
            }

            if (decorative.IsChecked != true && string.IsNullOrWhiteSpace(altBox.Text))
            {
                HueMessage.Show(dialog.Window, "The picture needs a description",
                    "Describe what the picture shows, or tick \"Decorative\" if it carries no information. Without one of the two the document cannot be exported.");
                return false;
            }

            return true;
        });

        string? result = dialog.Show(altBox);
        if (result == "apply")
        {
            image.Decorative = decorative.IsChecked == true;
            image.Alt = image.Decorative ? null : altBox.Text.Trim();
            if (!inHeader)
            {
                // An SVG's own size is the one its file gives, not that of the PNG drawn from it.
                image.WidthMm = width ?? (image.Svg is { } svg ? AccessibleDocWriter.Core.Svg.SvgPicture.OwnWidthMm(svg) : null);
            }

            return EditResult.Apply;
        }

        return result == "remove" ? EditResult.Remove : EditResult.Cancel;
    }

    private static FrameworkElement? FlowPreview(DocImage image)
    {
        var bitmap = Editor.FlowBridge.Bitmap(image.Data);
        if (bitmap is null)
        {
            return null;
        }

        var frame = new Border { Padding = new Thickness(10), Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Background = Editor.Paper.Page };
        frame.Child = new Image { Source = bitmap, MaxHeight = 120, MaxWidth = 420, Stretch = System.Windows.Media.Stretch.Uniform };
        return frame;
    }

    /// <summary>A number as typed on this computer, or with a decimal point.</summary>
    /// <summary>
    /// A new table's size, or what can be changed about the table the cursor is in: its caption, its
    /// header column, how its columns get their widths, how the cursor's column is set, and a row or
    /// a column more or less. Remove is offered when the table exists already.
    /// </summary>
    public static EditResult Table(Window owner, TableChoice choice, bool exists)
    {
        var dialog = new FormDialog(owner, exists ? "Table" : "New table");
        ComboBox? columns = null;
        TextBox? rows = null;
        if (!exists)
        {
            dialog.AddText("A simple table: the first row names the columns. Every row has the same number of cells, and a cell holds text. " +
                           "Rows and columns can be added and removed later, here.");
            columns = new ComboBox { Width = 120, HorizontalAlignment = HorizontalAlignment.Left };
            for (int n = 1; n <= DocTable.MostColumns; n++)
            {
                columns.Items.Add(n.ToString(CultureInfo.CurrentCulture));
            }

            columns.SelectedIndex = Math.Clamp(choice.Columns, 1, DocTable.MostColumns) - 1;
            dialog.Add("Columns (at most 10)", columns);
            rows = dialog.Add("Rows, the header row included", new TextBox { Text = choice.Rows.ToString(CultureInfo.CurrentCulture), Width = 120, HorizontalAlignment = HorizontalAlignment.Left });
        }

        var caption = dialog.Add("Caption: what the table shows, above it (for example: Results of round 1)", Spelled(new TextBox { Text = choice.Caption, TextWrapping = TextWrapping.Wrap }));
        var headerColumn = new CheckBox { Content = "The first column names the rows (a header column)", IsChecked = choice.HeaderColumn, Margin = new Thickness(0, 12, 0, 0) };
        dialog.AddElement(headerColumn);

        TableWidth[] modes = [TableWidth.FitFull, TableWidth.FitOwn, TableWidth.Even];
        var width = new ComboBox();
        width.Items.Add("Fitted to the content, across the full width");
        width.Items.Add("Fitted to the content, only as wide as needed");
        width.Items.Add("All columns the same width");
        width.SelectedIndex = Math.Max(0, Array.IndexOf(modes, choice.Width));
        dialog.Add("Column widths", width);

        ComboBox? align = null, change = null;
        string[] changes = [string.Empty, "row-below", "row-above", "row-remove", "column-right", "column-left", "column-remove"];
        if (exists && choice.Column > 0)
        {
            align = new ComboBox();
            align.Items.Add("Left");
            align.Items.Add("Centre");
            align.Items.Add("Right (for numbers)");
            align.SelectedIndex = (int)choice.Align;
            dialog.Add("Text of column " + choice.Column.ToString(CultureInfo.CurrentCulture) + ", the column the cursor is in", align);

            change = new ComboBox();
            foreach (string text in new[]
                     {
                         "Leave as they are", "Add a row below the cursor's row", "Add a row above the cursor's row", "Remove the cursor's row",
                         "Add a column right of the cursor's column", "Add a column left of the cursor's column", "Remove the cursor's column",
                     })
            {
                change.Items.Add(text);
            }

            change.SelectedIndex = 0;
            dialog.Add("Rows and columns", change);
            dialog.AddText("In the table: Tab goes to the next cell and adds a row after the last one, Shift+Tab goes back, Enter goes one row down.", "Text.Caption");
        }
        else if (exists)
        {
            dialog.AddText("Put the cursor into a cell to set its column's text left, centred or right, or to add or remove a row or a column.", "Text.Caption");
        }

        dialog.AddCancel();
        if (exists)
        {
            dialog.AddButton("Remove table", null, "remove");
        }

        int rowCount = choice.Rows;
        dialog.AddButton(exists ? "Apply" : "Insert", "Hue.Button.Primary", "apply", isDefault: true, validate: () =>
        {
            if (rows is not null && (!int.TryParse(rows.Text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out rowCount) || rowCount < 1 || rowCount > 100))
            {
                HueMessage.Show(dialog.Window, "The number of rows is not a number", "Enter how many rows the table has, the header row included: 1 to 100. More can be added later.");
                return false;
            }

            return true;
        });

        string? result = dialog.Show((UIElement?)columns ?? caption);
        if (result == "remove")
        {
            return EditResult.Remove;
        }

        if (result != "apply")
        {
            return EditResult.Cancel;
        }

        choice.Columns = columns is null ? choice.Columns : columns.SelectedIndex + 1;
        choice.Rows = rowCount;
        choice.Caption = caption.Text.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal).Trim();
        choice.HeaderColumn = headerColumn.IsChecked == true;
        choice.Width = modes[Math.Clamp(width.SelectedIndex, 0, modes.Length - 1)];
        if (align is not null)
        {
            choice.Align = (CellAlign)Math.Clamp(align.SelectedIndex, 0, 2);
        }

        choice.Change = change is null ? string.Empty : changes[Math.Clamp(change.SelectedIndex, 0, changes.Length - 1)];
        return EditResult.Apply;
    }

    public static bool TryNumber(string text, out double value) =>
        double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out value)
        || double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    /// <summary>What a new document starts with. Returns true when something was changed.</summary>
    public static bool Settings(Window owner)
    {
        var settings = App.Settings;
        var dialog = new FormDialog(owner, "Settings");
        dialog.AddText("What a new document starts with. The settings and the stored style sheets are kept in AccessibleDocWriter.json next to the program; nothing is written anywhere else.");
        var language = dialog.Add("Language of a new document", LanguageBox(settings.Language));
        var author = dialog.Add("Author of a new document", new TextBox { Text = settings.Author });
        var style = new ComboBox();
        foreach (var sheet in settings.Styles)
        {
            style.Items.Add(sheet.Name);
        }

        style.SelectedItem = settings.Styles.FirstOrDefault(s => string.Equals(s.Name, settings.DefaultStyle, StringComparison.OrdinalIgnoreCase))?.Name;
        dialog.Add("Style sheet of a new document, and of a document opened from elsewhere", style);

        var colours = new ComboBox();
        string[] modes = ["document", "windows", "always"];
        colours.Items.Add("As the document: paper and the style sheet's colours");
        colours.Items.Add("Windows' colours while a contrast theme is on");
        colours.Items.Add("Always Windows' colours");
        colours.SelectedIndex = Math.Max(0, Array.IndexOf(modes, settings.PageColours));
        dialog.Add("Page colours on screen", colours);
        dialog.AddText("Only what the page looks like here. The .docx and the PDF always have the style sheet's colours. " +
                       "Windows' colours are those of a contrast theme while one is on; without one they are plain black on white.", "Text.Caption");

        var otherFormats = new CheckBox
        {
            Content = "Accept other picture formats (BMP, TIFF, WebP, HEIF and whatever else Windows can read)",
            IsChecked = settings.OtherPictureFormats,
            Margin = new Thickness(0, 16, 0, 0),
        };
        dialog.AddElement(otherFormats);
        dialog.AddText("Off: pictures are taken as PNG, JPEG, GIF and SVG, which is what pictures for documents come in. " +
                       "On: any other picture is handed to the picture codecs installed on this computer, including ones from other makers, and converted to PNG. " +
                       "A faulty codec can be attacked with a picture built for it, and BMP and TIFF files are large and slow to convert. " +
                       "Turn this on only if you know where your pictures come from. " +
                       "A document that Windows marks as downloaded is always read with this off.", "Text.Caption");
        dialog.AddText("Settings file: " + App.SettingsPath, "Text.Caption");

        dialog.AddCancel();
        dialog.AddButton("Save", "Hue.Button.Primary", "apply", isDefault: true, validate: () =>
        {
            if (LanguageTag.IsValid(TagOf(language)))
            {
                return true;
            }

            HueMessage.Show(dialog.Window, "That is not a language tag", "Use a language code, optionally with a region: de-DE, en-GB, fr-FR.");
            return false;
        });

        if (dialog.Show(language) != "apply")
        {
            return false;
        }

        settings.Language = TagOf(language);
        settings.Author = author.Text.Trim();
        settings.PageColours = modes[Math.Clamp(colours.SelectedIndex, 0, modes.Length - 1)];
        settings.OtherPictureFormats = otherFormats.IsChecked == true;
        if (style.SelectedItem is string name)
        {
            settings.DefaultStyle = name;
        }

        return true;
    }

    /// <summary>
    /// The account of a document from elsewhere, before it is opened: what was taken over, changed
    /// and left behind, and what only looks like structure, each to be converted or left. Returns
    /// null when the person decides not to open it; else the suggestions to apply.
    /// </summary>
    public static List<ImportSuggestion>? Import(Window owner, string fileName, ImportReport report)
    {
        var dialog = new FormDialog(owner, "Opening " + fileName, 680);
        dialog.AddText((report.OwnFile
                           ? "This file was written by this app and has been changed in another program since: it now holds something the app cannot. "
                           : "This file was not written by this app. ") +
                       "Its content is taken over as far as the app can hold it; the file itself is not changed, " +
                       "and the result has to be saved under a name of its own.");
        if (report.Strict)
        {
            dialog.AddText("Windows marks this file as downloaded. It was therefore read with stricter checks: only PNG, JPEG and GIF pictures were taken from it, " +
                           "and a picture stored with its SVG was drawn anew from that SVG.", "Text.Caption");
        }

        var list = new StackPanel();
        void Group(string title, IReadOnlyList<string> lines)
        {
            if (lines.Count == 0)
            {
                return;
            }

            var heading = new TextBlock { Text = title.ToUpperInvariant(), Margin = new Thickness(0, 14, 0, 4) };
            heading.SetResourceReference(FrameworkElement.StyleProperty, "Text.Section");
            list.Children.Add(heading);
            foreach (string line in lines)
            {
                var text = new TextBlock { Text = "•  " + line, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) };
                text.SetResourceReference(FrameworkElement.StyleProperty, "Text.Body");
                list.Children.Add(text);
            }
        }

        Group("Taken over", [string.Join(", ", report.Kept)]);
        Group("Changed on the way", report.Changed);
        Group("Left behind", report.Dropped);

        var choices = new List<(CheckBox Box, ImportSuggestion Suggestion)>();
        if (report.Suggestions.Count > 0)
        {
            var heading = new TextBlock { Text = "LOOKS LIKE STRUCTURE, BUT IS ONLY FORMATTING", Margin = new Thickness(0, 14, 0, 4) };
            heading.SetResourceReference(FrameworkElement.StyleProperty, "Text.Section");
            list.Children.Add(heading);
            foreach (var suggestion in report.Suggestions)
            {
                var text = new TextBlock { Text = suggestion.Text, TextWrapping = TextWrapping.Wrap };
                var box = new CheckBox { Content = text, IsChecked = true, Margin = new Thickness(0, 6, 0, 2) };
                list.Children.Add(box);
                var examples = new TextBlock { Text = string.Join("\n", suggestion.Examples.Select(e => "“" + e + "”")), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(28, 0, 0, 4) };
                examples.SetResourceReference(FrameworkElement.StyleProperty, "Text.Caption");
                list.Children.Add(examples);
                choices.Add((box, suggestion));
            }
        }

        Group("What this app takes from a Word file", [ImportReport.Limits]);

        dialog.AddElement(new ScrollViewer { Content = list, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 8, 0, 0) });
        dialog.AddCancel("Don't open");
        var open = dialog.AddButton("Open", "Hue.Button.Primary", "open", isDefault: true);
        return dialog.Show(open) == "open" ? choices.Where(c => c.Box.IsChecked == true).Select(c => c.Suggestion).ToList() : null;
    }

    /// <summary>The same account as text, for the Check tab.</summary>
    public static string Describe(string fileName, ImportReport report)
    {
        var lines = new List<string> { "Opened from " + fileName + ".", string.Empty, "Taken over: " + string.Join(", ", report.Kept) + "." };
        if (report.Strict)
        {
            lines.Insert(1, "Windows marks the file as downloaded: it was read with stricter checks.");
        }
        if (report.Changed.Count > 0)
        {
            lines.Add(string.Empty);
            lines.Add("Changed on the way:");
            lines.AddRange(report.Changed.Select(c => "•  " + c));
        }

        if (report.Dropped.Count > 0)
        {
            lines.Add(string.Empty);
            lines.Add("Left behind:");
            lines.AddRange(report.Dropped.Select(c => "•  " + c));
        }

        return string.Join(Environment.NewLine, lines);
    }
}
