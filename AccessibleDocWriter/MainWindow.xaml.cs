using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using AccessibleDocWriter.Core.Checks;
using AccessibleDocWriter.Core.Docx;
using AccessibleDocWriter.Core.Fonts;
using AccessibleDocWriter.Dialogs;
using AccessibleDocWriter.Editor;
using HueThemeKit;
using Model = AccessibleDocWriter.Core.Model;

namespace AccessibleDocWriter;

/// <summary>
/// The one window: the page being written on the left; the document's properties, its style
/// sheet and the checks on the right. The page is a rich text box, but only for what the app's
/// model holds — every reading of it (<see cref="SyncModel"/>) goes through <see cref="FlowBridge"/>,
/// which knows headings, paragraphs, lists, terms, definitions, links, language marks and pictures,
/// and nothing else.
/// </summary>
public partial class MainWindow : Window
{
    private const double DipPerPoint = 96.0 / 72.0;
    private const double DipPerMm = 96.0 / 25.4;

    private readonly DispatcherTimer _checkTimer;
    private readonly List<TextElement> _elements = [];
    private Model.Document _doc = new();
    private List<Issue> _issues = [];

    /// <summary>The .docx the document is saved to; null for a new document and for one opened from elsewhere.</summary>
    private string? _path;

    /// <summary>True when the document differs from what was last saved or opened; worked out in <see cref="Recheck"/>.</summary>
    private bool _dirty;

    /// <summary>
    /// The fingerprint of the document as it was last saved or opened. Whether there is something to
    /// save is a comparison with it, not a count of change events: the text box raises those for the
    /// app's own restyling too. Null for a document that has no file of its own yet and so is always unsaved.
    /// </summary>
    private string? _savedSignature;

    /// <summary>True while the app itself changes the page or the panels; changes then are not the person's.</summary>
    private bool _loading;

    private string? _lastFolder;
    private string? _notice;

    public MainWindow(string? fileToOpen)
    {
        InitializeComponent();
        HueTitleBar.Attach(this);

        VersionText.Text = HueVersion.Text;
        SdkText.Text = HueVersion.Sdk is { } sdk ? "built with SDK " + sdk : string.Empty;
        RuntimeText.Text = "runtime " + HueVersion.Runtime;

        // The page's colours are paper's, or Windows' by the setting; set here and nowhere in the theme (Editor/Paper.cs).
        ApplyPageColours();
        HueContrast.Changed += (_, _) => ApplyPageColours();

        _checkTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _checkTimer.Tick += (_, _) => Recheck();

        BuildKindBox();
        BuildDocumentPanel();
        BuildStylesPanel();

        TextEditor.TextChanged += OnEditorTextChanged;
        TextEditor.SelectionChanged += OnEditorSelectionChanged;
        TextEditor.PreviewKeyDown += OnEditorPreviewKeyDown;
        TextEditor.PreviewMouseWheel += OnEditorMouseWheel;
        DataObject.AddPastingHandler(TextEditor, OnEditorPaste);
        PageScroll.PreviewMouseWheel += OnPageMouseWheel;
        SpellMenu.Attach(TextEditor, this, () => _doc.Language, Changed);
        PreviewKeyDown += OnWindowPreviewKeyDown;
        DragOver += OnDragOver;
        Drop += OnDrop;
        Closing += OnClosing;

        ShowDocument(NewDocument(), null);
        LoadFontsInBackground();

        if (!string.IsNullOrWhiteSpace(fileToOpen))
        {
            Loaded += (_, _) => OpenFile(fileToOpen!);
        }
    }

    // ── The document on the page ─────────────────────────────────────────────

    private static Model.Document NewDocument()
    {
        var doc = new Model.Document
        {
            Language = App.Settings.Language,
            Author = App.Settings.Author,
            Styles = App.Settings.NewSheet(),
        };
        doc.Blocks.Add(new Model.Block(Model.BlockKind.Heading, string.Empty, 1));
        return doc;
    }

    /// <summary>Puts a document on the page and into the panels. Nothing about it counts as changed afterwards.</summary>
    private void ShowDocument(Model.Document doc, string? path)
    {
        _loading = true;
        try
        {
            _doc = doc;
            _path = path;
            FlowBridge.Load(TextEditor.Document, doc);
            ApplyPage();
            FlowBridge.Restyle(TextEditor.Document, doc.Styles, ContentWidth, doc.Language);
            FillDocumentPanel();
            FillStylesPanel();

            // Forget the undo history of the document that was here before.
            TextEditor.IsUndoEnabled = false;
            TextEditor.IsUndoEnabled = true;
            TextEditor.CaretPosition = TextEditor.Document.ContentStart;
        }
        finally
        {
            _loading = false;
        }

        // What is on the page now is the saved state; anything that differs from it later is a change.
        SyncModel();
        _savedSignature = Model.DocumentSignature.Of(_doc);
        Recheck();
        UpdateKindBox();
        TextEditor.Focus();
    }

    /// <summary>The width of the text on the page, in the page's own unit.</summary>
    private double ContentWidth => Math.Max(80, TextEditor.Width - TextEditor.Padding.Left - TextEditor.Padding.Right);

    /// <summary>Gives the page the paper size and margins of the style sheet, and the document's language for spell checking.</summary>
    private void ApplyPage()
    {
        var sheet = _doc.Styles;
        TextEditor.Width = sheet.PageWidthPt * DipPerPoint;
        TextEditor.MinHeight = Math.Max(sheet.PageHeightPt * DipPerPoint, _sheetsHeight);
        TextEditor.Padding = new Thickness(sheet.MarginLeft * DipPerMm, sheet.MarginTop * DipPerMm, sheet.MarginRight * DipPerMm, sheet.MarginBottom * DipPerMm);
        try
        {
            if (Model.LanguageTag.IsValid(_doc.Language))
            {
                TextEditor.Language = XmlLanguage.GetLanguage(_doc.Language);
            }
        }
        catch (ArgumentException)
        {
            // A tag Windows does not know: spell checking keeps the language it had.
        }
    }

    /// <summary>Reads the page back into the document's blocks.</summary>
    private void SyncModel() => _doc.Blocks = FlowBridge.Read(TextEditor.Document, _doc.Styles, _elements);

    private void OnEditorTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        MarkChanged();
    }

    /// <summary>Something on the page or in a panel changed: the document is looked over again shortly, and that decides whether it is unsaved.</summary>
    private void MarkChanged()
    {
        _checkTimer.Stop();
        _checkTimer.Start();
    }

    /// <summary>Restyles the page, reads it, and runs the checks. Called a moment after the last change.</summary>
    private void Recheck()
    {
        _checkTimer.Stop();
        _loading = true;
        try
        {
            FlowBridge.RoomAroundTables(TextEditor.Document);
            FlowBridge.Restyle(TextEditor.Document, _doc.Styles, ContentWidth, _doc.Language);
        }
        finally
        {
            _loading = false;
        }

        SyncModel();
        Ask.TextLanguage = _doc.Language;
        UpdateOutline();
        bool wasDirty = _dirty;
        _dirty = _savedSignature is null || Model.DocumentSignature.Of(_doc) != _savedSignature;
        if (_dirty && !wasDirty)
        {
            _notice = null; // a line such as "Saved …" is no longer true
        }

        _issues = DocumentChecks.Run(_doc, _fontsReady ? FontLibrary.System : null);
        ShowIssues();
        UpdateStatus();
        UpdatePages();
    }

    // ── Checks ───────────────────────────────────────────────────────────────

    private void ShowIssues()
    {
        int fixes = _issues.Count(i => i.Level == IssueLevel.Fix), hints = _issues.Count - fixes;
        string ready = fixes == 0 ? "Ready to export" : fixes + " to fix";
        if (!Equals(ReadyPill.Content, ready))
        {
            ReadyPill.Content = ready;
            Announce("ready", ready);
        }

        System.Windows.Automation.AutomationProperties.SetName(ReadyButton, ready + ". Show what is left to fix");
        ReadyPill.SetResourceReference(StyleProperty, fixes == 0 ? "Hue.Pill.Ok" : "Hue.Pill.Warn");

        CheckSummary.Text = fixes == 0 && hints == 0
            ? "Nothing to fix. The document can be exported as PDF/UA and PDF/A."
            : fixes == 0
                ? "Nothing to fix. " + (hints == 1 ? "One hint is" : hints + " hints are") + " worth a look; they do not stop the export."
                : (fixes == 1 ? "One thing has" : fixes + " things have") + " to be fixed before the PDF can be written. Click one to go to its place.";

        IssueList.Children.Clear();
        foreach (var issue in _issues.OrderBy(i => i.Level))
        {
            var pill = new ContentControl { Content = issue.Level == IssueLevel.Fix ? "Fix" : "Hint", VerticalAlignment = VerticalAlignment.Top, MinWidth = 46 };
            pill.SetResourceReference(StyleProperty, issue.Level == IssueLevel.Fix ? "Hue.Pill.Warn" : "Hue.Pill");
            var text = new TextBlock { Text = issue.Message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 0, 0, 0) };
            text.SetResourceReference(StyleProperty, "Text.Body");
            var row = new DockPanel();
            DockPanel.SetDock(pill, Dock.Left);
            row.Children.Add(pill);
            row.Children.Add(text);

            var button = new Button { Content = row, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 8, 8, 8), Margin = new Thickness(0, 0, 0, 6), Height = double.NaN };
            button.SetResourceReference(StyleProperty, "Hue.Button.Ghost");
            System.Windows.Automation.AutomationProperties.SetName(button, (issue.Level == IssueLevel.Fix ? "Fix: " : "Hint: ") + issue.Message);
            var target = issue;
            button.Click += (_, _) => GoTo(target);
            IssueList.Children.Add(button);
        }
    }

    /// <summary>Puts the cursor into the block a finding is about; a finding about the whole document shows the panel it is fixed in.</summary>
    private void GoTo(Issue issue)
    {
        if (issue.Block < 0 || issue.Block >= _elements.Count)
        {
            bool look = issue.Message.Contains("style", StringComparison.OrdinalIgnoreCase) || issue.Message.Contains("font", StringComparison.OrdinalIgnoreCase)
                        || issue.Message.Contains("colour", StringComparison.OrdinalIgnoreCase);
            SideTabs.SelectedIndex = look ? 1 : 0;
            return;
        }

        GoToBlock(issue.Block);
    }

    private void OnReadyClick(object sender, RoutedEventArgs e) => SideTabs.SelectedItem = CheckTab;

    // ── Status, zoom, header ─────────────────────────────────────────────────

    private void UpdateStatus()
    {
        string name = _path is null ? "New document" : Path.GetFileName(_path);
        StatusText.Text = _notice ?? (name + (_dirty ? " · changed, not saved" : " · saved"));
        if (_path is null && !_dirty && _notice is null)
        {
            StatusText.Text = "New document";
        }

        Announce("status", StatusText.Text);
        StatusDot.SetResourceReference(ForegroundProperty, _dirty ? "Brush.Warn" : "Brush.Ok");

        // The Save button turns amber while there are changes that are not saved; the status bar says so in words.
        if (_dirty)
        {
            SaveButton.SetResourceReference(StyleProperty, "Hue.Button.Tonal.Warn");
        }
        else
        {
            SaveButton.ClearValue(StyleProperty); // back to the default button
        }

        SaveButton.ToolTip = _dirty ? "Save the changes as .docx (Ctrl+S, Alt+S)" : "Save as .docx (Ctrl+S, Alt+S)";
        System.Windows.Automation.AutomationProperties.SetName(SaveButton, _dirty ? "Save, there are unsaved changes" : "Save");
    }

    /// <summary>Shows a line in the status bar until the next change.</summary>
    private void Notice(string text)
    {
        _notice = text;
        UpdateStatus();
    }

    private readonly Dictionary<string, string> _said = new(StringComparer.Ordinal);

    /// <summary>
    /// Says something to a screen reader that the screen only shows: a status that changed, a notice,
    /// how many things are left to fix. Each kind of news is said once when it changes, politely,
    /// without moving the cursor.
    /// </summary>
    private void Announce(string kind, string text)
    {
        if (Announcer is null || string.IsNullOrWhiteSpace(text) || (_said.TryGetValue(kind, out var before) && before == text))
        {
            return;
        }

        _said[kind] = text;
        Announcer.Text = text;
        var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.FromElement(Announcer)
                   ?? System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(Announcer);
        peer?.RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
    }

    /// <summary>The button Alt and a letter stand for; null for a letter that has none.</summary>
    private Button? AltButton(Key key) => key switch
    {
        Key.N => NewButton,
        Key.O => OpenButton,
        Key.S => SaveButton,
        Key.A => SaveAsButton,
        Key.E => ExportButton,
        Key.T => BoldButton,
        Key.M => ItalicButton,
        Key.L => LinkButton,
        Key.G => LanguageButton,
        Key.F => FootnoteButton,
        Key.P => PictureButton,
        Key.B => TableButton,
        Key.U => OutdentButton,
        Key.D => IndentButton,
        _ => null,
    };

    /// <summary>The parts of the window that F6 goes round: the buttons, the text, the side panel, and the find bar while it is open.</summary>
    private void NextPane(bool back)
    {
        var panes = new List<Func<bool>>
        {
            () => NewButton.Focus(),
            () => TextEditor.Focus(),
            () => (SideTabs.SelectedItem as UIElement ?? SideTabs).Focus(),
        };
        if (FindOpen)
        {
            panes.Add(() => FindBox.Focus());
        }

        int now = TextEditor.IsKeyboardFocusWithin ? 1 : SideTabs.IsKeyboardFocusWithin ? 2 : FindBox.IsKeyboardFocusWithin ? 3 : 0;
        for (int step = 1; step <= panes.Count; step++)
        {
            int next = ((now + (back ? -step : step)) % panes.Count + panes.Count) % panes.Count;
            if (panes[next]())
            {
                return;
            }
        }
    }

    private void OnZoomChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (PageFrame is null || ZoomText is null)
        {
            return; // while the window is being built
        }

        double zoom = Math.Round(e.NewValue / 10) * 10 / 100;
        PageFrame.LayoutTransform = new ScaleTransform(zoom, zoom);
        ZoomText.Text = (zoom * 100).ToString("0") + " %";
    }

    private void OnEditorMouseWheel(object sender, MouseWheelEventArgs e)
    {
        // The text box takes the wheel although it never scrolls itself; the page's scroll viewer gets it.
        PageScroll.ScrollToVerticalOffset(PageScroll.VerticalOffset - e.Delta);
        e.Handled = true;
    }

    private void OnToggleHeaderClick(object sender, RoutedEventArgs e)
    {
        bool show = HeaderBlock.Visibility != Visibility.Visible;
        HeaderBlock.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ToolbarSettingsButton.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        HeaderToggleIcon.Data = Geometry.Parse(show ? "M4,10 L8,6 L12,10" : "M4,6 L8,10 L12,6");
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        if (!Ask.Settings(this))
        {
            return;
        }

        if (!App.SaveSettings())
        {
            HueMessage.Show(this, "The settings could not be saved",
                "The program's folder cannot be written, so the settings last until the program is closed.\n\n" + App.SettingsPath);
        }

        RefreshStoredSheets();
        ApplyPageColours();
    }

    // ── Fonts ────────────────────────────────────────────────────────────────

    private bool _fontsReady;

    /// <summary>
    /// Reading the font folder takes a moment, so it happens beside the window's start; once it is
    /// done the font lists are filled and the checks know which fonts can be embedded.
    /// </summary>
    private void LoadFontsInBackground()
    {
        Task.Run(() => FontLibrary.System.Families).ContinueWith(task =>
        {
            if (task.IsCompletedSuccessfully)
            {
                _fontsReady = true;
                SetFontChoices(task.Result);
                Recheck();
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // ── Keys for the whole window ────────────────────────────────────────────

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.N: OnNewClick(this, e); e.Handled = true; break;
                case Key.O: OnOpenClick(this, e); e.Handled = true; break;
                case Key.S: OnSaveClick(this, e); e.Handled = true; break;
                case Key.E: OnExportClick(this, e); e.Handled = true; break;
                case Key.K: OnLinkClick(this, e); e.Handled = true; break;
                case Key.L: OnLanguageClick(this, e); e.Handled = true; break;
                case Key.F: OpenFind(); e.Handled = true; break;
                case Key.OemPlus or Key.Add: ZoomBy(1); e.Handled = true; break;
                case Key.OemMinus or Key.Subtract: ZoomBy(-1); e.Handled = true; break;
                case Key.D0 or Key.NumPad0: ZoomSlider.Value = 100; e.Handled = true; break;
            }
        }
        else if (FindOpen && e.Key == Key.F3 && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift)
        {
            Step(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1);
            e.Handled = true;
        }
        else if (FindOpen && e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None && !FindBox.IsKeyboardFocusWithin && TextEditor.IsKeyboardFocusWithin)
        {
            CloseFind();
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Alt && e.Key == Key.System && AltButton(e.SystemKey) is { IsEnabled: true, IsVisible: true } button)
        {
            // Alt and a letter presses a button of the toolbar or the format bar. Done here and not by
            // access keys: those also fire without Alt when the cursor is in no text field, and a stray
            // letter must not start a new document.
            button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Alt && e.Key == Key.System && e.SystemKey is Key.Down or Key.Up && TextEditor.IsKeyboardFocusWithin)
        {
            StepHeading(back: e.SystemKey == Key.Up);
            e.Handled = true;
        }
        else if (e.Key == Key.F6 && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift)
        {
            NextPane(back: Keyboard.Modifiers == ModifierKeys.Shift);
            e.Handled = true;
        }
        else if (e.Key == Key.F7 && Keyboard.Modifiers == ModifierKeys.None)
        {
            // The Check tab: what is left to fix, and the spelling list.
            SideTabs.SelectedItem = CheckTab;
            CheckTab.Focus();
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.T)
        {
            OnTableClick(this, e);
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.F)
        {
            OnFootnoteClick(this, e);
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.P)
        {
            OnPictureClick(this, e);
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.S)
        {
            OnSaveAsClick(this, e);
            e.Handled = true;
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!ConfirmDiscard())
        {
            e.Cancel = true;
        }
    }
}
