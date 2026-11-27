using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using AccessibleDocWriter.Core.Checks;
using AccessibleDocWriter.Core.Images;
using AccessibleDocWriter.Core.Svg;
using AccessibleDocWriter.Dialogs;
using AccessibleDocWriter.Editor;
using HueThemeKit;
using Microsoft.Win32;
using Model = AccessibleDocWriter.Core.Model;

namespace AccessibleDocWriter;

/// <summary>An entry of the block-kind box: its icon and its word. The word is what a screen reader and typing find it by.</summary>
public sealed record KindChoice(Geometry Icon, string Text)
{
    public override string ToString() => Text;
}

/// <summary>What can be done to the text: a block's kind, strong and emphasis, links, language marks, pictures, list levels.</summary>
public partial class MainWindow
{
    private const int BulletIndex = 7, NumberIndex = 8, TermIndex = 9, DefinitionIndex = 10;

    private bool _kindUpdating;

    // ── The kind of the block at the cursor ──────────────────────────────────

    private void BuildKindBox()
    {
        _kindUpdating = true;
        void Add(string icon, string text) => KindBox.Items.Add(new KindChoice((Geometry)FindResource(icon), text));
        Add("AppIcon.Paragraph", "Paragraph");
        for (int level = 1; level <= 6; level++)
        {
            Add("AppIcon.Heading", "Heading " + level);
        }

        Add("AppIcon.Bullets", "Bulleted list");
        Add("AppIcon.Numbers", "Numbered list");
        Add("AppIcon.Term", "Term");
        Add("AppIcon.Definition", "Definition");
        KindBox.SelectedIndex = 0;
        _kindUpdating = false;
    }

    private void OnEditorSelectionChanged(object sender, RoutedEventArgs e)
    {
        MarkOutline();
        if (!_loading)
        {
            UpdateKindBox();
        }
    }

    /// <summary>Shows in the box what the block at the cursor is; nothing while the cursor is on a picture.</summary>
    private void UpdateKindBox()
    {
        var paragraph = TextEditor.Selection.Start.Paragraph;
        int index = -1;
        if (paragraph is not null)
        {
            if (FlowBridge.ListOf(paragraph) is { } list)
            {
                index = FlowBridge.IsOrdered(list) ? NumberIndex : BulletIndex;
            }
            else
            {
                index = BlockMeta.GetKind(paragraph) switch
                {
                    Model.BlockKind.Heading => Math.Clamp(BlockMeta.GetLevel(paragraph), 1, 6),
                    Model.BlockKind.Term => TermIndex,
                    Model.BlockKind.Definition => DefinitionIndex,
                    _ => 0,
                };
            }
        }

        // In a table there is no kind to choose: a cell is a cell.
        bool inTable = CurrentTable() is not null;
        if (inTable)
        {
            index = -1;
        }

        TableButtonText.Text = inTable ? "Edit table" : "Table";
        System.Windows.Automation.AutomationProperties.SetName(TableButton, inTable ? "Edit table" : "Table");
        _kindUpdating = true;
        KindBox.SelectedIndex = index;
        _kindUpdating = false;
        bool onPicture = CurrentPicture() is not null;
        PictureButtonText.Text = onPicture ? "Edit picture" : "Picture";
        System.Windows.Automation.AutomationProperties.SetName(PictureButton, onPicture ? "Edit picture" : "Picture");
        bool inList = paragraph is not null && FlowBridge.ListOf(paragraph) is not null;
        IndentButton.IsEnabled = inList;
        OutdentButton.IsEnabled = inList;
    }

    private void OnKindChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_kindUpdating || _loading || KindBox.SelectedIndex < 0)
        {
            return;
        }

        ApplyKind(KindBox.SelectedIndex);
    }

    /// <summary>The paragraphs the selection touches, in reading order.</summary>
    private List<Paragraph> SelectedParagraphs()
    {
        TextPointer start = TextEditor.Selection.Start, end = TextEditor.Selection.End;
        return FlowBridge.Paragraphs(TextEditor.Document.Blocks).Select(p => p.Paragraph)
            .Where(p => p.ContentEnd.CompareTo(start) >= 0 && p.ContentStart.CompareTo(end) <= 0 && FlowBridge.TableOf(p) is null).ToList();
    }

    private void ApplyKind(int index)
    {
        var first = TextEditor.Selection.Start.Paragraph;
        if (first is null)
        {
            UpdateKindBox();
            return;
        }

        if (FlowBridge.InTable(TextEditor.Selection.Start) || FlowBridge.InTable(TextEditor.Selection.End))
        {
            Notice("A table's cell holds text only: no heading and no list.");
            UpdateKindBox();
            return;
        }

        TextEditor.Focus();
        var list = FlowBridge.ListOf(first);
        if (index is BulletIndex or NumberIndex)
        {
            // WPF's own list commands build and take apart the list structure.
            bool wantNumbers = index == NumberIndex;
            if (list is null || FlowBridge.IsOrdered(list) != wantNumbers)
            {
                (wantNumbers ? EditingCommands.ToggleNumbering : EditingCommands.ToggleBullets).Execute(null, TextEditor);
            }
        }
        else
        {
            if (list is not null)
            {
                (FlowBridge.IsOrdered(list) ? EditingCommands.ToggleNumbering : EditingCommands.ToggleBullets).Execute(null, TextEditor);
            }

            var (kind, level) = index switch
            {
                >= 1 and <= 6 => (Model.BlockKind.Heading, index),
                TermIndex => (Model.BlockKind.Term, 1),
                DefinitionIndex => (Model.BlockKind.Definition, 1),
                _ => (Model.BlockKind.Paragraph, 1),
            };
            foreach (var paragraph in SelectedParagraphs().Where(p => FlowBridge.ListOf(p) is null))
            {
                BlockMeta.SetKind(paragraph, kind);
                BlockMeta.SetLevel(paragraph, level);
            }
        }

        Changed();
    }

    /// <summary>After a change made through a button or a key the app handles itself: restyle and check at once.</summary>
    private void Changed()
    {
        MarkChanged();
        Recheck();
        UpdateKindBox();
    }

    // ── Keys in the text ─────────────────────────────────────────────────────

    private void OnEditorPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var modifiers = Keyboard.Modifiers;
        var paragraph = TextEditor.Selection.Start.Paragraph;
        bool inList = paragraph is not null && FlowBridge.ListOf(paragraph) is not null;

        // Alt+1 to Alt+6 make the block a heading of that level, Alt+0 a paragraph again. With Alt held
        // Windows reports the key as a system key. Only Alt alone counts: AltGr (Ctrl+Alt) types ² and ³.
        if (modifiers == ModifierKeys.Alt)
        {
            int level = (e.Key == Key.System ? e.SystemKey : e.Key) switch
            {
                Key.D0 => 0,
                Key.D1 => 1,
                Key.D2 => 2,
                Key.D3 => 3,
                Key.D4 => 4,
                Key.D5 => 5,
                Key.D6 => 6,
                _ => -1,
            };
            if (level >= 0)
            {
                ApplyKind(level); // the kind box's own order: 0 is Paragraph, 1 to 6 the headings
                e.Handled = true;
                return;
            }
        }

        // Ctrl+Tab always leaves the text for the next control (with Shift, the one before): in a list
        // Tab itself changes the level, and nobody working by keyboard may be held there.
        if (e.Key == Key.Tab && (modifiers & ModifierKeys.Control) != 0 && (modifiers & ModifierKeys.Alt) == 0)
        {
            TextEditor.MoveFocus(new TraversalRequest((modifiers & ModifierKeys.Shift) != 0 ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next));
            e.Handled = true;
            return;
        }

        if (TableKey(e.Key, modifiers))
        {
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Tab && inList && (modifiers == ModifierKeys.None || modifiers == ModifierKeys.Shift))
        {
            ChangeLevel(deeper: modifiers == ModifierKeys.None);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter && modifiers == ModifierKeys.Shift)
        {
            e.Handled = true; // a line break inside a block is not something the model has
            return;
        }

        if (e.Key == Key.Enter && modifiers == ModifierKeys.None && paragraph is not null && !inList && TextEditor.Selection.IsEmpty)
        {
            e.Handled = EnterAfter(paragraph);
            return;
        }

        // Formatting the model does not have: underline, alignment, line spacing, font size, super- and subscript.
        if ((modifiers & ModifierKeys.Control) != 0
            && e.Key is Key.U or Key.R or Key.J or Key.D1 or Key.D2 or Key.D5 or Key.OemOpenBrackets or Key.OemCloseBrackets or Key.OemPlus)
        {
            e.Handled = true;
        }
    }

    /// <summary>
    /// Enter at the end of a heading starts a paragraph, at the end of a term a definition; in an
    /// empty definition it ends the definitions. Returns true when the key was dealt with here.
    /// </summary>
    private bool EnterAfter(Paragraph paragraph)
    {
        var kind = BlockMeta.GetKind(paragraph);
        if (kind is not (Model.BlockKind.Heading or Model.BlockKind.Term or Model.BlockKind.Definition)
            || !new TextRange(TextEditor.CaretPosition, paragraph.ContentEnd).IsEmpty)
        {
            return false;
        }

        if (kind == Model.BlockKind.Definition && new TextRange(paragraph.ContentStart, paragraph.ContentEnd).IsEmpty)
        {
            BlockMeta.SetKind(paragraph, Model.BlockKind.Paragraph);
            Changed();
            return true;
        }

        EditingCommands.EnterParagraphBreak.Execute(null, TextEditor);
        var created = TextEditor.CaretPosition.Paragraph;
        if (created is not null && !ReferenceEquals(created, paragraph))
        {
            BlockMeta.SetKind(created, kind == Model.BlockKind.Heading ? Model.BlockKind.Paragraph : Model.BlockKind.Definition);
            BlockMeta.SetLevel(created, 1);
        }

        Changed();
        return true;
    }

    /// <summary>Only plain text is taken from the clipboard: formatting from elsewhere is exactly what the app keeps out.</summary>
    /// <summary>
    /// Pasting brings plain text only. With no text on the clipboard but a picture (a screenshot, a
    /// copied picture, a picture file copied in Explorer), the picture is inserted, through the same
    /// dialog as any other picture: it does not get in undescribed.
    /// </summary>
    private void OnEditorPaste(object sender, DataObjectPastingEventArgs e)
    {
        if (e.SourceDataObject.GetDataPresent(DataFormats.UnicodeText, true))
        {
            // A cell holds one text: lines pasted into a table follow on in the cell, a space between.
            if (FlowBridge.InTable(TextEditor.Selection.Start) && e.SourceDataObject.GetData(DataFormats.UnicodeText, true) is string pasted
                && pasted.IndexOfAny(['\r', '\n', '\t']) >= 0)
            {
                e.CancelCommand();
                string line = string.Join(' ', pasted.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        TextEditor.Selection.Text = line;
                        TextEditor.Selection.Select(TextEditor.Selection.End, TextEditor.Selection.End);
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
                    {
                        Notice("The text could not be pasted here.");
                    }
                }));
                return;
            }

            e.FormatToApply = DataFormats.UnicodeText;
            return;
        }

        e.CancelCommand();
        if (ClipboardPicture() is { } data)
        {
            // After the paste command has ended: a dialog must not open in the middle of it.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (PictureFrom(data) is { } image)
                {
                    InsertPicture(image);
                }
            }));
        }
    }

    /// <summary>The picture on the clipboard as a file's bytes: a copied picture as PNG, or the first copied picture file. Null for none.</summary>
    private static byte[]? ClipboardPicture()
    {
        try
        {
            if (Clipboard.ContainsFileDropList())
            {
                foreach (string? path in Clipboard.GetFileDropList())
                {
                    if (path is not null && PictureExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)
                        && new FileInfo(path) is { Exists: true, Length: <= LargestPicture })
                    {
                        return File.ReadAllBytes(path);
                    }
                }
            }

            if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } bitmap)
            {
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using var stream = new MemoryStream();
                encoder.Save(stream);
                return stream.ToArray();
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or IOException or UnauthorizedAccessException
            or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            // The clipboard is held by another program, or what is on it cannot be read: nothing is pasted.
        }

        return null;
    }

    private static readonly string[] PictureExtensions = [".png", ".jpg", ".jpeg", ".svg", ".gif", ".bmp", ".tif", ".tiff"];

    private const long LargestPicture = 64 * 1024 * 1024;

    // ── Strong, emphasis, list levels ────────────────────────────────────────

    private void OnBoldClick(object sender, RoutedEventArgs e)
    {
        TextEditor.Focus();
        EditingCommands.ToggleBold.Execute(null, TextEditor);
    }

    private void OnItalicClick(object sender, RoutedEventArgs e)
    {
        TextEditor.Focus();
        EditingCommands.ToggleItalic.Execute(null, TextEditor);
    }

    private void OnIndentClick(object sender, RoutedEventArgs e) => ChangeLevel(deeper: true);

    private void OnOutdentClick(object sender, RoutedEventArgs e) => ChangeLevel(deeper: false);

    /// <summary>How many list levels an item reaches down: 1 for an item with no items under it.</summary>
    private static int Reach(ListItem item)
    {
        int below = 0;
        foreach (var block in item.Blocks)
        {
            if (block is System.Windows.Documents.List list)
            {
                foreach (var child in list.ListItems)
                {
                    below = Math.Max(below, Reach(child));
                }
            }
        }

        return 1 + below;
    }

    /// <summary>
    /// Moves the list items of the selection one level in or out. In: they go under the item above
    /// them, with what is under them. Out: they go after the item they were under, and the items that
    /// followed them stay below them. The app moves the items itself: the text box's own indenting
    /// only shifts a paragraph's margin when it does not find a list to its liking.
    /// </summary>
    private void ChangeLevel(bool deeper)
    {
        var selection = TextEditor.Selection;
        if (selection.Start.Paragraph?.Parent is not ListItem first || first.Parent is not System.Windows.Documents.List list)
        {
            return;
        }

        // The items from the selection's first to its last, when both lie in the same list; else the first alone.
        var items = new List<ListItem> { first };
        if (selection.End.Paragraph?.Parent is ListItem last && !ReferenceEquals(last, first) && ReferenceEquals(last.Parent, list))
        {
            var run = new List<ListItem>();
            for (ListItem? at = first; at is not null; at = at.NextListItem)
            {
                run.Add(at);
                if (ReferenceEquals(at, last))
                {
                    items = run;
                    break;
                }
            }
        }

        if (deeper)
        {
            if (first.PreviousListItem is null)
            {
                Notice("The first item of a list has no item to go under.");
                return;
            }

            if (FlowBridge.Depth(first) + items.Max(item => Reach(item)) > 3)
            {
                Notice("Lists go three levels deep.");
                return;
            }
        }
        else if (list.Parent is not ListItem)
        {
            Notice("The item is on the first level already.");
            return;
        }

        // Where the cursor is, as a count from the start of its paragraph: moving an element takes its positions with it.
        var home = TextEditor.CaretPosition.Paragraph;
        int offset = home is null ? 0 : home.ContentStart.GetOffsetToPosition(TextEditor.CaretPosition);

        System.Windows.Documents.List Under(ListItem item)
        {
            if (item.Blocks.LastBlock is System.Windows.Documents.List under)
            {
                return under;
            }

            under = new System.Windows.Documents.List { MarkerStyle = list.MarkerStyle };
            item.Blocks.Add(under);
            return under;
        }

        TextEditor.BeginChange();
        try
        {
            if (deeper)
            {
                var under = Under(first.PreviousListItem!);
                foreach (var item in items)
                {
                    list.ListItems.Remove(item);
                    under.ListItems.Add(item);
                }
            }
            else
            {
                var parent = (ListItem)list.Parent;
                var outer = (System.Windows.Documents.List)parent.Parent;
                var rest = new List<ListItem>();
                for (ListItem? at = items[^1].NextListItem; at is not null; at = at.NextListItem)
                {
                    rest.Add(at);
                }

                if (rest.Count > 0)
                {
                    var under = Under(items[^1]);
                    foreach (var item in rest)
                    {
                        list.ListItems.Remove(item);
                        under.ListItems.Add(item);
                    }
                }

                ListItem after = parent;
                foreach (var item in items)
                {
                    list.ListItems.Remove(item);
                    outer.ListItems.InsertAfter(after, item);
                    after = item;
                }

                if (list.ListItems.Count == 0)
                {
                    parent.Blocks.Remove(list);
                }
            }
        }
        finally
        {
            TextEditor.EndChange();
        }

        TextEditor.Focus();
        if (home is not null)
        {
            TextEditor.CaretPosition = home.ContentStart.GetPositionAtOffset(offset) ?? home.ContentStart;
        }

        Changed();
    }

    // ── Links, language marks and footnotes ──────────────────────────────────

    private void OnLinkClick(object sender, RoutedEventArgs e)
    {
        if (InlineMarks.Link(this, TextEditor))
        {
            Changed();
        }

        TextEditor.Focus();
    }

    private void OnLanguageClick(object sender, RoutedEventArgs e)
    {
        if (InlineMarks.Language(this, TextEditor, _doc.Language))
        {
            Changed();
        }

        TextEditor.Focus();
    }

    /// <summary>The footnote whose number stands right before or after the cursor, or null.</summary>
    private InlineUIContainer? CurrentNote()
    {
        var caret = TextEditor.CaretPosition;
        foreach (var direction in new[] { LogicalDirection.Backward, LogicalDirection.Forward })
        {
            // The number may be the neighbour itself, or the last or first thing inside a neighbouring run's end.
            var at = caret;
            for (int step = 0; step < 4 && at is not null; step++)
            {
                if (at.GetAdjacentElement(direction) is InlineUIContainer mark && BlockMeta.GetNote(mark) is not null)
                {
                    return mark;
                }

                var context = at.GetPointerContext(direction);
                if (context is TextPointerContext.Text or TextPointerContext.None)
                {
                    break;
                }

                at = at.GetNextContextPosition(direction);
            }
        }

        return null;
    }

    /// <summary>Adds a footnote at the cursor, or edits or removes the one whose number the cursor stands at.</summary>
    private void OnFootnoteClick(object sender, RoutedEventArgs e)
    {
        var existing = CurrentNote();
        if (existing is null && FlowBridge.InTable(TextEditor.Selection.End))
        {
            Notice("A footnote cannot stand in a table. Put it in the text before or after the table.");
            return;
        }

        if (existing is null && TextEditor.Selection.End.Paragraph is null)
        {
            Notice("A footnote belongs to text. Put the cursor after the word it explains.");
            return;
        }

        var text = existing is not null ? BlockMeta.GetNote(existing)! : new List<Model.Inline>();
        switch (Ask.Footnote(this, ref text, _doc.Styles, _doc.Language, existing is not null))
        {
            case EditResult.Apply:
                if (existing is not null)
                {
                    BlockMeta.SetNote(existing, text);
                }
                else
                {
                    // After the selection's end: the note explains what was selected, or the word before the cursor.
                    try
                    {
                        var placed = FlowBridge.NoteMark(text, TextEditor.Selection.End);
                        TextEditor.CaretPosition = placed.ElementEnd;
                    }
                    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                    {
                        HueMessage.Show(this, "The footnote could not be set here", "Put the cursor inside a paragraph, a heading or a list item.");
                        return;
                    }
                }

                break;
            case EditResult.Remove when existing is not null:
                existing.SiblingInlines?.Remove(existing);
                break;
            default:
                TextEditor.Focus();
                return;
        }

        Changed();
        TextEditor.Focus();
    }

    // ── Pictures ─────────────────────────────────────────────────────────────

    /// <summary>The picture the cursor is on, or null.</summary>
    private BlockUIContainer? CurrentPicture()
    {
        var position = TextEditor.Selection.Start;
        var container = position.Parent as BlockUIContainer ?? position.GetAdjacentElement(LogicalDirection.Forward) as BlockUIContainer;
        return container is not null && BlockMeta.GetImage(container) is not null ? container : null;
    }

    /// <summary>
    /// Asks for a picture file and returns the picture: PNG or JPEG as they are, an SVG with the PNG
    /// drawn from it, anything else Windows can read converted to PNG. Null when none was chosen or it
    /// cannot be used; the reason has then been shown.
    /// </summary>
    private Model.DocImage? ChoosePicture()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose a picture",
            Filter = "Pictures (*.png;*.jpg;*.jpeg;*.svg;*.gif;*.bmp;*.tif;*.tiff)|*.png;*.jpg;*.jpeg;*.svg;*.gif;*.bmp;*.tif;*.tiff|All files (*.*)|*.*",
            CheckFileExists = true,
        };
        if (StartFolder() is { } folder)
        {
            dialog.InitialDirectory = folder;
        }

        if (dialog.ShowDialog(this) != true)
        {
            return null;
        }

        byte[] data;
        try
        {
            data = File.ReadAllBytes(dialog.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            HueMessage.Show(this, "The picture could not be read", ex.Message);
            return null;
        }

        return PictureFrom(data);
    }

    /// <summary>
    /// A picture from a file's bytes: PNG or JPEG as they are, an SVG with the PNG drawn from it,
    /// anything else Windows can read converted to PNG. Null when it cannot be used; the reason has then been shown.
    /// </summary>
    private Model.DocImage? PictureFrom(byte[] data)
    {
        if (SvgReader.LooksLikeSvg(data))
        {
            // An SVG is read by the app itself; drawing its PNG copy takes a moment for a large one.
            Model.DocImage? picture;
            string reason;
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                (picture, reason) = SvgPicture.Create(data);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }

            if (picture is null)
            {
                HueMessage.Show(this, "The SVG cannot be used", reason);
            }

            return picture;
        }

        if (ImageReader.Problem(data) is { } problem)
        {
            // Not a PNG or JPEG the app's files can hold: Windows converts it to PNG where it can.
            if (ToPng(data, App.Settings.OtherPictureFormats) is { } png)
            {
                return new Model.DocImage { Data = png };
            }

            // Refused for its format and not for a fault: say which it is, and where that can be changed.
            string? kind = ImageReader.KindOf(data);
            if (!App.Settings.OtherPictureFormats && !ImageReader.IsEverydayKind(kind))
            {
                HueMessage.Show(this, "This picture format is not taken",
                    (kind is null ? "The picture is not a PNG, JPEG, GIF or SVG file." : "The picture is a " + kind + " file.") +
                    " The app takes PNG, JPEG, GIF and SVG. Other formats are switched off to begin with: they are read by whatever picture codecs this computer has installed, " +
                    "and large ones are slow to convert.\n\nSave the picture as PNG or JPEG and insert that. Or, if you know where your pictures come from, " +
                    "allow other formats under Settings (the gear at the top right): \"Accept other picture formats\".");
                return null;
            }

            HueMessage.Show(this, "The picture cannot be used", problem);
            return null;
        }

        return new Model.DocImage { Data = data };
    }

    private void OnPictureClick(object sender, RoutedEventArgs e)
    {
        if (CurrentPicture() is { } current)
        {
            var existing = BlockMeta.GetImage(current)!;
            switch (Ask.Picture(this, existing, inHeader: false, exists: true))
            {
                case EditResult.Remove:
                    current.SiblingBlocks?.Remove(current);
                    break;
                case EditResult.Cancel:
                    return;
            }

            Changed();
            return;
        }

        if (ChoosePicture() is not { } image)
        {
            return;
        }

        InsertPicture(image);
    }

    /// <summary>Asks what a new picture shows and, when that is said, puts it into the text.</summary>
    private void InsertPicture(Model.DocImage image)
    {
        if (Ask.Picture(this, image, inHeader: false, exists: false) == EditResult.Apply)
        {
            InsertBlock(image);
        }
    }

    private void InsertBlock(Model.DocImage image)
    {
        // The picture becomes a block of its own, after the top-level block the cursor is in.
        Block? anchor = null;
        for (DependencyObject? at = TextEditor.Selection.Start.Parent; at is FrameworkContentElement element; at = element.Parent)
        {
            if (at is Block block && element.Parent is FlowDocument)
            {
                anchor = block;
            }
        }

        var container = FlowBridge.ImageBlock(image);
        if (anchor is not null)
        {
            TextEditor.Document.Blocks.InsertAfter(anchor, container);
        }
        else
        {
            TextEditor.Document.Blocks.Add(container);
        }

        // A paragraph after the picture, if it is the last block, so there is somewhere to write on.
        if (ReferenceEquals(TextEditor.Document.Blocks.LastBlock, container))
        {
            TextEditor.Document.Blocks.Add(new Paragraph());
        }

        Changed();
        TextEditor.Focus();
    }
}
