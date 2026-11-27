using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using AccessibleDocWriter.Editor;
using Model = AccessibleDocWriter.Core.Model;

namespace AccessibleDocWriter;

/// <summary>
/// The outline: the document's headings as a tree, as a PDF viewer shows a file's bookmarks, and
/// the very tree the exported PDF carries as its bookmarks. A click goes to the heading; Alt+Down
/// and Alt+Up go to the next and the previous heading from the text. The text box cannot tell a
/// screen reader which paragraphs are headings, so this is the way from heading to heading.
/// </summary>
public partial class MainWindow
{
    /// <summary>What the outline was last built from, so it is built anew only when the headings changed.</summary>
    private string _outlineOf = "\u0000";

    /// <summary>The block each outline entry stands for, in the order of the entries.</summary>
    private readonly List<int> _outlineBlocks = [];

    /// <summary>Builds the outline from the document as the page now has it.</summary>
    private void UpdateOutline()
    {
        var headings = new List<(int Block, int Level, string Text)>();
        for (int i = 0; i < _doc.Blocks.Count && i < _elements.Count; i++)
        {
            var block = _doc.Blocks[i];
            if (block.Kind == Model.BlockKind.Heading && !string.IsNullOrWhiteSpace(block.PlainText))
            {
                headings.Add((i, Math.Clamp(block.Level, 1, 6), block.PlainText.Trim()));
            }
        }

        string of = string.Join("\n", headings.Select(h => h.Block + "\t" + h.Level + "\t" + h.Text));
        if (of == _outlineOf)
        {
            MarkOutline();
            return; // the same headings: the list stays as it is, and so does the place in it
        }

        _outlineOf = of;
        _outlineBlocks.Clear();
        OutlineList.Children.Clear();
        OutlineEmpty.Visibility = headings.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (block, level, text) in headings)
        {
            var words = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
            words.SetResourceReference(StyleProperty, level == 1 ? "Text.Body" : "Text.Caption");
            var button = new Button
            {
                Content = words,
                Tag = block,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness((level - 1) * 16, 0, 0, 2), // deeper levels stand further in
                Height = double.NaN,
                BorderThickness = new Thickness(3, 0, 0, 0),
                ToolTip = "Go to this heading",
            };
            button.SetResourceReference(StyleProperty, "Hue.Button.Ghost");
            System.Windows.Automation.AutomationProperties.SetName(button, "Heading " + level + ": " + text);
            int target = block;
            button.Click += (_, _) => GoToBlock(target);
            _outlineBlocks.Add(block);
            OutlineList.Children.Add(button);
        }

        MarkOutline();
    }

    /// <summary>The block index of the heading the cursor is under; -1 above the first heading.</summary>
    private int CurrentHeading()
    {
        var at = TextEditor.CaretPosition.Paragraph is { } paragraph ? (TextElement?)FlowBridge.TableOf(paragraph) ?? paragraph : CurrentPicture();
        int here = at is null ? -1 : _elements.IndexOf(at);
        int found = -1;
        foreach (int block in _outlineBlocks)
        {
            if (here >= 0 && block <= here)
            {
                found = block;
            }
        }

        return found;
    }

    /// <summary>Marks the outline entry of the heading the cursor is under: a bar at its side, and in its name.</summary>
    private void MarkOutline()
    {
        int current = CurrentHeading();
        foreach (var button in OutlineList.Children.OfType<Button>())
        {
            bool here = button.Tag is int block && block == current;
            if (here)
            {
                button.SetResourceReference(BorderBrushProperty, "Brush.Accent");
            }
            else
            {
                button.BorderBrush = System.Windows.Media.Brushes.Transparent;
            }

            System.Windows.Automation.AutomationProperties.SetItemStatus(button, here ? "current" : string.Empty);
        }
    }

    /// <summary>Puts the cursor at the start of a block and brings it into view.</summary>
    private void GoToBlock(int index)
    {
        if (index < 0 || index >= _elements.Count)
        {
            return;
        }

        var element = _elements[index];
        try
        {
            var start = PositionAt(element, 0);
            TextEditor.Selection.Select(start, start);
            if (TopOf(element, 0) is { } top)
            {
                ScrollPageTo(top);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return; // the block left the page since the list was made
        }

        TextEditor.Focus();
    }

    /// <summary>Goes to the next or the previous heading from where the cursor is, and says which it is.</summary>
    private void StepHeading(bool back)
    {
        if (_outlineBlocks.Count == 0)
        {
            Notice("The document has no headings.");
            return;
        }

        var at = TextEditor.CaretPosition.Paragraph is { } paragraph ? (TextElement?)FlowBridge.TableOf(paragraph) ?? paragraph : CurrentPicture();
        int here = at is null ? -1 : _elements.IndexOf(at);
        int target = back ? _outlineBlocks.LastOrDefault(b => b < here, -1) : _outlineBlocks.FirstOrDefault(b => b > here, -1);
        if (target < 0)
        {
            Notice(back ? "This is the first heading." : "This is the last heading.");
            return;
        }

        GoToBlock(target);
        if (target < _doc.Blocks.Count)
        {
            Announce("heading", "Heading " + Math.Clamp(_doc.Blocks[target].Level, 1, 6) + ": " + _doc.Blocks[target].PlainText.Trim());
        }
    }

    // ── The page's colours on screen ─────────────────────────────────────────

    /// <summary>
    /// Shows the page in the colours the setting asks for: paper and the style sheet's, or Windows'
    /// own (always, or while a contrast theme is on). Called at the start, after the settings were
    /// changed, and when Windows switches a contrast theme on or off.
    /// </summary>
    private void ApplyPageColours()
    {
        string mode = App.Settings.PageColours;
        Paper.WindowsColours = mode == "always" || (mode == "windows" && SystemParameters.HighContrast);
        TextEditor.Background = Paper.Page;
        TextEditor.Foreground = Paper.Ink;
        TextEditor.CaretBrush = Paper.Ink;
        if (_checkTimer is not null)
        {
            Recheck(); // the text takes its colours anew, and the sheets are drawn anew
        }
    }
}
