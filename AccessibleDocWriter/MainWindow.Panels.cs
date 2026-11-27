using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AccessibleDocWriter.Core.Layout;
using AccessibleDocWriter.Core.Model;
using AccessibleDocWriter.Dialogs;
using AccessibleDocWriter.Editor;
using HueThemeKit;

namespace AccessibleDocWriter;

/// <summary>The two panels beside the page that are built from fields: the document's properties and its style sheet.</summary>
public partial class MainWindow
{
    private static readonly string[] SlotNames = ["Left", "Centre", "Right"];

    /// <summary>What puts a panel's fields in step with the document; run whenever a document or a style sheet is put in place.</summary>
    private readonly List<Action> _documentRefresh = [];
    private readonly List<Action> _styleRefresh = [];
    private readonly List<string> _storedNames = [];
    private List<string> _families = [];

    private ComboBox _storedBox = null!;
    private ComboBox _fontBox = null!;
    private ComboBox _entryBox = null!;
    private ComboBox _entryFontBox = null!;

    // ── Building blocks ──────────────────────────────────────────────────────

    private static void SectionTitle(Panel host, string text)
    {
        var title = new TextBlock { Text = text.ToUpperInvariant(), Margin = new Thickness(0, 22, 0, 2) };
        title.SetResourceReference(StyleProperty, "Text.Section");
        host.Children.Add(title);
    }

    private static void Note(Panel host, string text)
    {
        var note = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        note.SetResourceReference(StyleProperty, "Text.Caption");
        host.Children.Add(note);
    }

    /// <summary>A field with its label above it; the label is also the field's name for a screen reader.</summary>
    private static T Field<T>(Panel host, string label, T control)
        where T : FrameworkElement
    {
        var caption = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 4) };
        caption.SetResourceReference(StyleProperty, "Text.Caption");
        host.Children.Add(caption);
        AutomationProperties.SetName(control, label);
        host.Children.Add(control);
        return control;
    }

    /// <summary>Runs a panel's refresh actions without their changes counting as the person's.</summary>
    private void Refresh(List<Action> actions)
    {
        bool was = _loading;
        _loading = true;
        try
        {
            foreach (var action in actions)
            {
                action();
            }
        }
        finally
        {
            _loading = was;
        }
    }

    // ── Document ─────────────────────────────────────────────────────────────

    private void FillDocumentPanel() => Refresh(_documentRefresh);

    private void BuildDocumentPanel()
    {
        var host = DocumentPanel;
        SectionTitle(host, "Properties");

        TextBox Text(string label, Func<string> get, Action<string> set, bool lines = false, bool words = true)
        {
            var box = Field(host, label, new TextBox());
            if (words)
            {
                // The document's own words: checked in its language, as it is when the field is entered.
                box.GotKeyboardFocus += (_, _) => Ask.Spelled(box);
            }

            if (lines)
            {
                box.TextWrapping = TextWrapping.Wrap;
                box.MinLines = 2;
                box.MaxLines = 5;
            }

            _documentRefresh.Add(() => box.Text = get());
            box.TextChanged += (_, _) =>
            {
                if (!_loading)
                {
                    set(box.Text);
                    MarkChanged();
                }
            };
            return box;
        }

        Text("Title (required): what the document is called", () => _doc.Title, v => _doc.Title = v);

        var language = Field(host, "Language (required): the language the document is written in", Ask.LanguageBox(string.Empty));
        _documentRefresh.Add(() => language.Text = _doc.Language);
        language.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) =>
        {
            if (!_loading)
            {
                _doc.Language = Ask.TagOf(language);
                Ask.TextLanguage = _doc.Language;
                ApplyPage();
                MarkChanged();
            }
        }));

        Text("Description (optional)", () => _doc.Description, v => _doc.Description = v, lines: true);
        Text("Author (optional)", () => _doc.Author, v => _doc.Author = v, words: false); // a name is not a word to check
        Text("Keywords (optional), separated by commas", () => _doc.Keywords, v => _doc.Keywords = v);

        SectionTitle(host, "Header pictures");
        Note(host, "A logo or a pictogram at the top of every page: left, centre or right. All are " +
                   "set to the height given under Styles.");
        for (int slot = 0; slot < 3; slot++)
        {
            int at = slot;
            var button = new Button { HorizontalContentAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
            host.Children.Add(button);
            _documentRefresh.Add(() =>
            {
                var image = _doc.Header.Slots().Where(s => s.Slot == at).Select(s => s.Image).FirstOrDefault();
                string state = image is null ? "choose a picture"
                    : image.Decorative ? "decorative picture"
                    : string.IsNullOrWhiteSpace(image.Alt) ? "picture without a description"
                    : "“" + image.Alt!.Trim() + "”";
                button.Content = SlotNames[at] + ": " + state;
            });
            button.Click += (_, _) => EditHeaderPicture(at);
        }

        SectionTitle(host, "Footer");
        CheckBox Switch(string label, Func<bool> get, Action<bool> set)
        {
            var box = new CheckBox { Content = label, Margin = new Thickness(0, 10, 0, 0) };
            box.SetResourceReference(StyleProperty, "Hue.Switch");
            host.Children.Add(box);
            _documentRefresh.Add(() => box.IsChecked = get());
            void Flip()
            {
                if (!_loading)
                {
                    set(box.IsChecked == true);
                    MarkChanged();
                }
            }

            box.Checked += (_, _) => Flip();
            box.Unchecked += (_, _) => Flip();
            return box;
        }

        Switch("Document title, on the left", () => _doc.Footer.ShowTitle, v => _doc.Footer.ShowTitle = v);
        _pageNumberSwitch = Switch(PageNumberLabel(), () => _doc.Footer.ShowPageNumbers, v => _doc.Footer.ShowPageNumbers = v);
        _documentRefresh.Add(ShowPageNumberLabel);
        Note(host, "The page number is written in the document's language. Header and footer are page furniture: in the PDF a screen reader skips them. The page shows both as they will be; they are changed here, not on the page.");
    }

    /// <summary>The footer switch for the page number; its label shows how the number is written in the document's language.</summary>
    private CheckBox? _pageNumberSwitch;

    private string PageNumberLabel() => "Page number, on the right (" + LayoutEngine.PageLabelPattern(_doc.Language) + ")";

    private void ShowPageNumberLabel()
    {
        if (_pageNumberSwitch is { } box && !Equals(box.Content, PageNumberLabel()))
        {
            box.Content = PageNumberLabel();
        }
    }

    private void EditHeaderPicture(int slot)
    {
        var existing = _doc.Header.Slots().Where(s => s.Slot == slot).Select(s => s.Image).FirstOrDefault();
        if (existing is not null)
        {
            switch (Ask.Picture(this, existing, inHeader: true, exists: true))
            {
                case EditResult.Remove:
                    _doc.Header.Set(slot, null);
                    break;
                case EditResult.Cancel:
                    return;
            }
        }
        else
        {
            if (ChoosePicture() is not { } image)
            {
                return;
            }

            if (Ask.Picture(this, image, inHeader: true, exists: false) != EditResult.Apply)
            {
                return;
            }

            _doc.Header.Set(slot, image);
        }

        FillDocumentPanel();
        MarkChanged();
    }

    // ── Styles ───────────────────────────────────────────────────────────────

    private void FillStylesPanel()
    {
        RefreshStoredSheets();
        Refresh(_styleRefresh);
    }

    /// <summary>A change to the style sheet: the page takes the new look at once.</summary>
    private void StylesChanged()
    {
        if (_loading)
        {
            return;
        }

        ApplyPage();
        Changed();
    }

    private TextStyle CurrentEntry() => _doc.Styles.Entries().ElementAt(Math.Max(0, _entryBox.SelectedIndex)).Style;

    private void BuildStylesPanel()
    {
        var host = StylesPanel;

        // ── stored sheets
        SectionTitle(host, "Style sheet");
        Note(host, "How each kind of block looks. Set it up once, store it under a name, and use it for other documents. " +
                   "The document's own sheet is saved inside its .docx as Word styles.");
        _storedBox = Field(host, "Stored style sheets", new ComboBox());
        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        host.Children.Add(buttons);
        Button Command(string text, string tip, Action run, string? style = null)
        {
            var button = new Button { Content = text, ToolTip = tip, Margin = new Thickness(0, 0, 8, 8) };
            if (style is not null)
            {
                button.SetResourceReference(StyleProperty, style);
            }

            button.Click += (_, _) => run();
            buttons.Children.Add(button);
            return button;
        }

        Command("Use", "Give this document the stored style sheet chosen above", UseStoredSheet, "Hue.Button.Tonal");
        Command("Store", "Store this document's style sheet under the name below", () => StoreSheet(makeDefault: false));
        Command("Store as default", "Store it, and start new documents with it", () => StoreSheet(makeDefault: true));
        Command("Delete", "Delete the stored style sheet chosen above", DeleteStoredSheet);

        var name = Field(host, "Name of this document's style sheet", new TextBox());
        _styleRefresh.Add(() => name.Text = _doc.Styles.Name);
        name.TextChanged += (_, _) =>
        {
            if (!_loading && name.Text.Trim().Length > 0)
            {
                _doc.Styles.Name = name.Text.Trim();
            }
        };

        // ── page
        SectionTitle(host, "Page");
        _fontBox = Field(host, "Font of the document", new ComboBox());
        _styleRefresh.Add(() => SelectFont(_fontBox, _doc.Styles.Font, withDocumentFont: false));
        _fontBox.SelectionChanged += (_, _) =>
        {
            if (!_loading && _fontBox.SelectedItem is string font)
            {
                _doc.Styles.Font = font;
                StylesChanged();
            }
        };

        Choice(host, "Paper", [("A4 (210 × 297 mm)", "A4"), ("Letter (8.5 × 11 in)", "Letter")], () => _doc.Styles.Paper, v => _doc.Styles.Paper = v);
        var margins = new UniformGrid { Columns = 2 };
        host.Children.Add(margins);
        Number(Cell(margins), "Margin top (mm)", () => _doc.Styles.MarginTop, v => _doc.Styles.MarginTop = v, 10, 60);
        Number(Cell(margins), "Margin bottom (mm)", () => _doc.Styles.MarginBottom, v => _doc.Styles.MarginBottom = v, 10, 60);
        Number(Cell(margins), "Margin left (mm)", () => _doc.Styles.MarginLeft, v => _doc.Styles.MarginLeft = v, 10, 60);
        Number(Cell(margins), "Margin right (mm)", () => _doc.Styles.MarginRight, v => _doc.Styles.MarginRight = v, 10, 60);

        // ── one entry per kind of block
        SectionTitle(host, "Text styles");
        _entryBox = Field(host, "Style of", new ComboBox());
        foreach (var (entry, _) in new StyleSheet().Entries())
        {
            _entryBox.Items.Add(entry);
        }

        _entryBox.SelectedIndex = 6; // Paragraph
        _entryBox.SelectionChanged += (_, _) =>
        {
            if (!_loading)
            {
                Refresh(_styleRefresh);
            }
        };

        _entryFontBox = Field(host, "Font", new ComboBox());
        _styleRefresh.Add(() => SelectFont(_entryFontBox, CurrentEntry().Font, withDocumentFont: true));
        _entryFontBox.SelectionChanged += (_, _) =>
        {
            if (!_loading && _entryFontBox.SelectedIndex >= 0)
            {
                CurrentEntry().Font = _entryFontBox.SelectedIndex == 0 ? null : _entryFontBox.SelectedItem as string;
                StylesChanged();
            }
        };

        var text = new UniformGrid { Columns = 2 };
        host.Children.Add(text);
        Number(Cell(text), "Size (pt)", () => CurrentEntry().Size, v => CurrentEntry().Size = v, 6, 72);
        Number(Cell(text), "Line height (× size)", () => CurrentEntry().LineHeight, v => CurrentEntry().LineHeight = v, 1, 3);
        Number(Cell(text), "Space before (pt)", () => CurrentEntry().SpaceBefore, v => CurrentEntry().SpaceBefore = v, 0, 72);
        Number(Cell(text), "Space after (pt)", () => CurrentEntry().SpaceAfter, v => CurrentEntry().SpaceAfter = v, 0, 72);
        Check(host, "Bold", () => CurrentEntry().Bold, v => CurrentEntry().Bold = v);
        Check(host, "Italic", () => CurrentEntry().Italic, v => CurrentEntry().Italic = v);
        Colour(host, "Colour (#RRGGBB)", () => CurrentEntry().Color, v => CurrentEntry().Color = v, () => CurrentEntry().Size >= 18 || (CurrentEntry().Size >= 14 && CurrentEntry().Bold),
            ground: () => ReferenceEquals(CurrentEntry(), _doc.Styles.TableHeader) ? (_doc.Styles.TableHeaderBackground, "the colour behind header cells")
                : ReferenceEquals(CurrentEntry(), _doc.Styles.TableCell) ? (_doc.Styles.TableCellBackground, "the colour behind cells")
                : null);

        // ── lists, definitions, links, header
        SectionTitle(host, "Lists, links and header");
        var marks = new UniformGrid { Columns = 2 };
        host.Children.Add(marks);
        (string, BulletMark)[] bullets = [("● Disc", BulletMark.Disc), ("○ Circle", BulletMark.Circle), ("■ Square", BulletMark.Square)];
        (string, NumberMark)[] numbers =
        [
            ("1. 2. 3.", NumberMark.Decimal), ("a. b. c.", NumberMark.LowerLatin), ("A. B. C.", NumberMark.UpperLatin),
            ("i. ii. iii.", NumberMark.LowerRoman), ("I. II. III.", NumberMark.UpperRoman),
        ];
        for (int level = 0; level < 3; level++)
        {
            int at = level;
            Choice(Cell(marks), "Bullet, level " + (at + 1), bullets, () => _doc.Styles.Bullets[at], v => _doc.Styles.Bullets[at] = v);
            Choice(Cell(marks), "Number, level " + (at + 1), numbers, () => _doc.Styles.Numbers[at], v => _doc.Styles.Numbers[at] = v);
        }

        var lengths = new UniformGrid { Columns = 2 };
        host.Children.Add(lengths);
        Number(Cell(lengths), "List indent per level (pt)", () => _doc.Styles.ListIndent, v => _doc.Styles.ListIndent = v, 9, 54);
        Number(Cell(lengths), "Definition indent (pt)", () => _doc.Styles.DefinitionIndent, v => _doc.Styles.DefinitionIndent = v, 0, 72);
        Number(Cell(lengths), "Header picture height (mm)", () => _doc.Styles.HeaderImageHeight, v => _doc.Styles.HeaderImageHeight = v, 5, 30);
        Colour(host, "Link colour (#RRGGBB); links are underlined as well", () => _doc.Styles.LinkColor, v => _doc.Styles.LinkColor = v, () => false);

        // ── tables: the colour behind the cells; their text is the styles "Table header" and "Table cell" above
        SectionTitle(host, "Tables");
        Note(host, "The text of a table is set by the styles \"Table header\", \"Table cell\" and \"Table caption\" above. " +
                   "The space before and after \"Table cell\" is the space above and below the whole table.");
        Colour(host, "Colour behind header cells (#RRGGBB)", () => _doc.Styles.TableHeaderBackground, v => _doc.Styles.TableHeaderBackground = v,
            () => _doc.Styles.TableHeader.Size >= 18 || (_doc.Styles.TableHeader.Size >= 14 && _doc.Styles.TableHeader.Bold), () => _doc.Styles.TableHeader.Color);
        Colour(host, "Colour behind the other cells (#RRGGBB)", () => _doc.Styles.TableCellBackground, v => _doc.Styles.TableCellBackground = v,
            () => _doc.Styles.TableCell.Size >= 18 || (_doc.Styles.TableCell.Size >= 14 && _doc.Styles.TableCell.Bold), () => _doc.Styles.TableCell.Color);
    }

    /// <summary>A cell of a two-column grid, for two short fields side by side.</summary>
    private static StackPanel Cell(Panel grid)
    {
        var cell = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        grid.Children.Add(cell);
        return cell;
    }

    private void Number(Panel host, string label, Func<double> get, Action<double> set, double min, double max)
    {
        var box = Field(host, label, new TextBox());
        _styleRefresh.Add(() => box.Text = get().ToString("0.##", CultureInfo.CurrentCulture));
        box.TextChanged += (_, _) =>
        {
            if (!_loading && Ask.TryNumber(box.Text, out double value) && value >= min && value <= max && Math.Abs(value - get()) > 0.0001)
            {
                set(value);
                StylesChanged();
            }
        };
        box.ToolTip = string.Create(CultureInfo.CurrentCulture, $"{min:0.#} to {max:0.#}");
    }

    private void Check(Panel host, string label, Func<bool> get, Action<bool> set)
    {
        var box = new CheckBox { Content = label, Margin = new Thickness(0, 10, 0, 0) };
        host.Children.Add(box);
        _styleRefresh.Add(() => box.IsChecked = get());
        void Apply()
        {
            if (!_loading)
            {
                set(box.IsChecked == true);
                StylesChanged();
            }
        }

        box.Checked += (_, _) => Apply();
        box.Unchecked += (_, _) => Apply();
    }

    private void Choice<T>(Panel host, string label, IReadOnlyList<(string Text, T Value)> items, Func<T> get, Action<T> set)
    {
        var box = Field(host, label, new ComboBox());
        foreach (var (text, _) in items)
        {
            box.Items.Add(text);
        }

        _styleRefresh.Add(() =>
        {
            var current = get();
            int index = -1;
            for (int i = 0; i < items.Count; i++)
            {
                if (EqualityComparer<T>.Default.Equals(items[i].Value, current))
                {
                    index = i;
                }
            }

            box.SelectedIndex = index;
        });
        box.SelectionChanged += (_, _) =>
        {
            if (!_loading && box.SelectedIndex >= 0)
            {
                set(items[box.SelectedIndex].Value);
                StylesChanged();
            }
        };
    }

    /// <summary>
    /// A colour field with a swatch that opens the colour picker, and the colour's contrast on white.
    /// The swatch shows a colour of the document, so its brush comes from the page's palette, not from the theme.
    /// </summary>
    private void Colour(Panel host, string label, Func<string> get, Action<string> set, Func<bool> largeText, Func<string>? textOn = null,
        Func<(string Colour, string Name)?>? ground = null)
    {
        var box = new TextBox { Width = 110, MaxLength = 7 };
        // The swatch is a button: a click opens the colour picker.
        var swatch = new Button { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Pick a colour" };
        swatch.SetResourceReference(StyleProperty, "App.Swatch");
        AutomationProperties.SetName(swatch, "Pick a colour: " + label);
        swatch.Click += (_, _) =>
        {
            var picker = new ColorPickerWindow(box.Text, largeText()) { Owner = this };
            if (picker.ShowDialog() == true && picker.SelectedHex is { } chosen)
            {
                box.Text = chosen; // the field's own change handler applies it
            }
        };
        var contrast = new TextBlock { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        contrast.SetResourceReference(StyleProperty, "Text.Caption");
        var row = new DockPanel();
        DockPanel.SetDock(box, Dock.Left);
        DockPanel.SetDock(swatch, Dock.Left);
        row.Children.Add(box);
        row.Children.Add(swatch);
        row.Children.Add(contrast);
        Field(host, label, row);
        AutomationProperties.SetName(box, label);

        void Show()
        {
            if (!Rgb.TryParse(box.Text.Trim(), out var color))
            {
                contrast.Text = "not a colour";
                return;
            }

            swatch.Background = Paper.Of(color.ToString());
            double need = largeText() ? 3.0 : 4.5;
            if (textOn is not null)
            {
                // A colour behind text: what counts is how the text stands out from it.
                double stands = Rgb.Contrast(Rgb.Parse(textOn(), Rgb.Parse(StyleSheet.Ink)), color);
                contrast.Text = string.Create(CultureInfo.CurrentCulture, $"{stands:0.0}:1 with its text, needs {need:0.0}:1 — {(stands >= need ? "passes" : "too close to the text's colour")}");
                return;
            }

            // A table's text stands on the colour behind its cells, any other text on white.
            if (ground?.Invoke() is { } behind)
            {
                double there = Rgb.Contrast(color, Rgb.Parse(behind.Colour, Rgb.White));
                contrast.Text = string.Create(CultureInfo.CurrentCulture, $"{there:0.0}:1 on {behind.Name}, needs {need:0.0}:1 — {(there >= need ? "passes" : "too close to it")}");
                return;
            }

            double ratio = Rgb.Contrast(color, Rgb.White);
            contrast.Text = string.Create(CultureInfo.CurrentCulture, $"{ratio:0.0}:1 on white, needs {need:0.0}:1 — {(ratio >= need ? "passes" : "too light")}");
        }

        _styleRefresh.Add(() =>
        {
            box.Text = get();
            Show();
        });
        box.TextChanged += (_, _) =>
        {
            if (_loading)
            {
                return;
            }

            Show();
            if (Rgb.TryParse(box.Text.Trim(), out var color) && !string.Equals(color.ToString(), get(), StringComparison.OrdinalIgnoreCase))
            {
                set(color.ToString());
                StylesChanged();
            }
        };
    }

    // ── Fonts ────────────────────────────────────────────────────────────────

    /// <summary>The fonts that can be embedded, once the font folder has been read.</summary>
    private void SetFontChoices(IReadOnlyList<string> families)
    {
        _families = families.ToList();
        Refresh(_styleRefresh);
    }

    /// <summary>Fills a font box and selects the font; a font that is not installed is still listed, so it is not lost by looking.</summary>
    private void SelectFont(ComboBox box, string? font, bool withDocumentFont)
    {
        box.Items.Clear();
        if (withDocumentFont)
        {
            box.Items.Add("(the document's font)");
        }

        foreach (string family in _families)
        {
            box.Items.Add(family);
        }

        if (string.IsNullOrWhiteSpace(font))
        {
            box.SelectedIndex = withDocumentFont ? 0 : -1;
            return;
        }

        if (!_families.Contains(font, StringComparer.OrdinalIgnoreCase))
        {
            box.Items.Add(font);
        }

        box.SelectedItem = box.Items.OfType<string>().FirstOrDefault(f => string.Equals(f, font, StringComparison.OrdinalIgnoreCase));
    }

    // ── Stored style sheets ──────────────────────────────────────────────────

    private void RefreshStoredSheets()
    {
        bool was = _loading;
        _loading = true;
        try
        {
            _storedNames.Clear();
            _storedBox.Items.Clear();
            foreach (var sheet in App.Settings.Styles)
            {
                _storedNames.Add(sheet.Name);
                _storedBox.Items.Add(sheet.Name + (string.Equals(sheet.Name, App.Settings.DefaultStyle, StringComparison.OrdinalIgnoreCase) ? "  (default)" : string.Empty));
            }

            int at = _storedNames.FindIndex(n => string.Equals(n, _doc.Styles.Name, StringComparison.OrdinalIgnoreCase));
            _storedBox.SelectedIndex = at >= 0 ? at : 0;
        }
        finally
        {
            _loading = was;
        }
    }

    private string? ChosenStoredName() => _storedBox.SelectedIndex >= 0 && _storedBox.SelectedIndex < _storedNames.Count ? _storedNames[_storedBox.SelectedIndex] : null;

    private void SaveSettingsOrSay()
    {
        if (!App.SaveSettings())
        {
            HueMessage.Show(this, "The settings could not be saved",
                "The program's folder cannot be written, so the stored style sheets last until the program is closed.\n\n" + App.SettingsPath);
        }
    }

    private void UseStoredSheet()
    {
        if (ChosenStoredName() is { } name && App.Settings.Find(name) is { } sheet)
        {
            _doc.Styles = sheet.Clone();
            FillStylesPanel();
            StylesChanged();
            Notice("The document now uses the style sheet “" + name + "”.");
        }
    }

    private void StoreSheet(bool makeDefault)
    {
        App.Settings.Store(_doc.Styles);
        if (makeDefault)
        {
            App.Settings.DefaultStyle = _doc.Styles.Name;
        }

        SaveSettingsOrSay();
        RefreshStoredSheets();
        Notice("Stored the style sheet “" + _doc.Styles.Name + "”" + (makeDefault ? " as the default for new documents." : "."));
    }

    private void DeleteStoredSheet()
    {
        if (ChosenStoredName() is not { } name)
        {
            return;
        }

        if (App.Settings.Styles.Count <= 1)
        {
            HueMessage.Show(this, "The last style sheet stays", "There is always one stored style sheet for new documents to start from.");
            return;
        }

        if (HueConfirm.Ask(this, "Delete the style sheet?", "“" + name + "” is removed from the stored style sheets. Documents that use it keep their look.", "Delete", destructive: true))
        {
            App.Settings.Remove(name);
            SaveSettingsOrSay();
            RefreshStoredSheets();
        }
    }
}
