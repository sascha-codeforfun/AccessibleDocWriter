using System;
using System.Linq;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using AccessibleDocWriter.Core.Layout;
using AccessibleDocWriter.Dialogs;
using AccessibleDocWriter.Editor;
using Model = AccessibleDocWriter.Core.Model;

namespace AccessibleDocWriter;

/// <summary>
/// Tables in the text: the Table button and its dialog, and the keys inside a table. A table is
/// kept simple on purpose (a header row, the same number of cells in every row, text in a cell),
/// so there is little to do: Tab and Shift+Tab go from cell to cell, Enter goes down, and rows,
/// columns and the caption are changed through the dialog.
/// </summary>
public partial class MainWindow
{
    /// <summary>The table the cursor is in, or null.</summary>
    private Table? CurrentTable() => FlowBridge.TableOf(TextEditor.Selection.Start.Parent);

    private void OnTableClick(object sender, RoutedEventArgs e)
    {
        var table = CurrentTable();
        if (table is null)
        {
            InsertTable();
            return;
        }

        var meta = BlockMeta.GetTable(table)!;
        var cell = FlowBridge.CellOf(TextEditor.Selection.Start);
        var (row, column) = cell is null ? (0, 0) : FlowBridge.PlaceOf(table, cell);
        var choice = new TableChoice
        {
            Columns = meta.ColumnCount,
            Rows = FlowBridge.Rows(table).Count,
            Caption = FlowBridge.CaptionOf(table),
            HeaderColumn = meta.HeaderColumn,
            Width = meta.Width,
            Column = cell is null ? 0 : column + 1,
            Align = cell is null || column >= meta.ColumnCount ? Model.CellAlign.Left : meta.Columns[column],
        };

        switch (Ask.Table(this, choice, exists: true))
        {
            case EditResult.Remove:
                table.SiblingBlocks?.Remove(table);
                Changed();
                TextEditor.Focus();
                return;
            case EditResult.Cancel:
                TextEditor.Focus();
                return;
        }

        int rows = FlowBridge.Rows(table).Count;
        TextEditor.BeginChange();
        try
        {
            FlowBridge.SetCaption(table, choice.Caption);
            meta.HeaderColumn = choice.HeaderColumn;
            meta.Width = choice.Width;
            if (cell is not null && column < meta.ColumnCount)
            {
                meta.Columns[column] = choice.Align;
            }

            switch (choice.Change)
            {
                case "row-below":
                    FlowBridge.AddRow(table, ++row);
                    break;
                case "row-above":
                    FlowBridge.AddRow(table, row);
                    break;
                case "row-remove" when rows > 1:
                    FlowBridge.RemoveRow(table, row);
                    row = Math.Min(row, rows - 2);
                    break;
                case "column-right" when FlowBridge.AddColumn(table, column + 1):
                    column++;
                    break;
                case "column-left":
                    FlowBridge.AddColumn(table, column);
                    break;
                case "column-remove" when meta.ColumnCount > 1:
                    FlowBridge.RemoveColumn(table, column);
                    column = Math.Min(column, meta.ColumnCount - 1);
                    break;
            }
        }
        finally
        {
            TextEditor.EndChange();
        }

        Changed();
        string? said = choice.Change switch
        {
            "row-remove" when rows <= 1 => "A table keeps at least one row. To take the table away, use Remove table.",
            "column-remove" when choice.Columns <= 1 => "A table keeps at least one column. To take the table away, use Remove table.",
            "column-right" or "column-left" when choice.Columns >= Model.DocTable.MostColumns => "A table has at most ten columns.",
            _ => null,
        };
        if (said is not null)
        {
            Notice(said);
        }

        if (cell is not null)
        {
            GoToCell(table, row, column, select: false);
        }

        TextEditor.Focus();
    }

    /// <summary>Asks for a new table's size and puts it after the block the cursor is in.</summary>
    private void InsertTable()
    {
        var choice = new TableChoice();
        if (Ask.Table(this, choice, exists: false) != EditResult.Apply)
        {
            TextEditor.Focus();
            return;
        }

        var source = Model.DocTable.Create(choice.Columns, choice.Rows);
        source.Caption = choice.Caption;
        source.HeaderColumn = choice.HeaderColumn;
        source.Width = choice.Width;
        var table = FlowBridge.TableBlock(source);

        // The table becomes a block of its own, after the top-level block the cursor is in.
        Block? anchor = null;
        for (DependencyObject? at = TextEditor.Selection.Start.Parent; at is FrameworkContentElement element; at = element.Parent)
        {
            if (at is Block block && element.Parent is FlowDocument)
            {
                anchor = block;
            }
        }

        TextEditor.BeginChange();
        try
        {
            // In place of an empty paragraph, after anything else.
            if (anchor is Paragraph empty && new TextRange(empty.ContentStart, empty.ContentEnd).IsEmpty && empty.PreviousBlock is not null and not Table)
            {
                TextEditor.Document.Blocks.InsertBefore(empty, table);
            }
            else if (anchor is not null)
            {
                TextEditor.Document.Blocks.InsertAfter(anchor, table);
            }
            else
            {
                TextEditor.Document.Blocks.Add(table);
            }

            FlowBridge.RoomAroundTables(TextEditor.Document);
        }
        finally
        {
            TextEditor.EndChange();
        }

        Changed();
        GoToCell(table, 0, 0, select: false);
        TextEditor.Focus();
        Announce("table", "Table with " + choice.Columns + (choice.Columns == 1 ? " column and " : " columns and ") + choice.Rows + (choice.Rows == 1 ? " row" : " rows") + " inserted. The cursor is in its first header cell.");
    }

    /// <summary>Puts the cursor into a cell; with <paramref name="select"/> the cell's text is selected, so typing replaces it.</summary>
    private void GoToCell(Table table, int row, int column, bool select)
    {
        var rows = FlowBridge.Rows(table);
        if (rows.Count == 0)
        {
            return;
        }

        var line = rows[Math.Clamp(row, 0, rows.Count - 1)];
        if (line.Cells.Count == 0)
        {
            return;
        }

        var cell = line.Cells[Math.Clamp(column, 0, line.Cells.Count - 1)];
        try
        {
            var start = FlowBridge.StartOf(cell);
            var end = select && start.Paragraph is { } paragraph ? paragraph.ContentEnd : start;
            TextEditor.Selection.Select(start, end);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            // The cell left the page meanwhile: the cursor stays where it is.
        }
    }

    /// <summary>
    /// The keys of a table. Tab: the next cell, and after the last cell a new row. Shift+Tab: the
    /// cell before. Enter: the cell below, and from the last row out of the table, to the text
    /// after it. Returns true when the key was dealt with here.
    /// </summary>
    private bool TableKey(Key key, ModifierKeys modifiers)
    {
        bool tab = key == Key.Tab && modifiers is ModifierKeys.None or ModifierKeys.Shift;
        bool enter = key == Key.Enter && modifiers == ModifierKeys.None;
        if ((!tab && !enter) || CurrentTable() is not { } table || BlockMeta.GetTable(table) is not { } meta)
        {
            return false;
        }

        var rows = FlowBridge.Rows(table);
        int columns = Math.Max(1, meta.ColumnCount);
        if (FlowBridge.CellOf(TextEditor.Selection.Start) is not { } cell)
        {
            // In the caption: on into the table. (Shift+Tab stays.)
            if (modifiers == ModifierKeys.None)
            {
                GoToCell(table, 0, 0, select: tab);
                SayCell(table, 0, 0);
            }

            return true;
        }

        var (row, column) = FlowBridge.PlaceOf(table, cell);
        if (enter)
        {
            if (row + 1 < rows.Count)
            {
                GoToCell(table, row + 1, column, select: false);
                SayCell(table, row + 1, column);
            }
            else
            {
                LeaveTable(table);
            }

            return true;
        }

        int next = row * columns + column + (modifiers == ModifierKeys.Shift ? -1 : 1);
        if (next < 0)
        {
            return true; // the first cell: there is none before it
        }

        if (next >= rows.Count * columns)
        {
            TextEditor.BeginChange();
            try
            {
                FlowBridge.AddRow(table, rows.Count);
            }
            finally
            {
                TextEditor.EndChange();
            }

            Changed();
        }

        GoToCell(table, next / columns, next % columns, select: true);
        SayCell(table, next / columns, next % columns);
        return true;
    }

    /// <summary>Says which cell the cursor came to: what its column is called, and its row.</summary>
    private void SayCell(Table table, int row, int column)
    {
        var rows = FlowBridge.Rows(table);
        string name = rows.Count > 0 && column < rows[0].Cells.Count ? new TextRange(rows[0].Cells[column].ContentStart, rows[0].Cells[column].ContentEnd).Text.Trim() : string.Empty;
        Announce("cell", (row == 0 ? "Header row" : "Row " + (row + 1)) + ", column " + (column + 1) + (row > 0 && name.Length > 0 ? ": " + name : string.Empty));
    }

    /// <summary>Puts the cursor into the text after a table; a paragraph is made there when none follows.</summary>
    private void LeaveTable(Table table)
    {
        if (table.NextBlock is not Paragraph after)
        {
            after = new Paragraph();
            TextEditor.BeginChange();
            try
            {
                TextEditor.Document.Blocks.InsertAfter(table, after);
            }
            finally
            {
                TextEditor.EndChange();
            }

            Changed();
        }

        TextEditor.Selection.Select(after.ContentStart, after.ContentStart);
    }

    /// <summary>Gives every table on the page the column widths the layout worked out, so the page shows the columns the PDF will have.</summary>
    private void ShowColumnWidths(LayoutResult layout)
    {
        bool was = _loading;
        _loading = true;
        try
        {
            for (int index = 0; index < _elements.Count; index++)
            {
                if (_elements[index] is Table table && layout.TableColumns.TryGetValue(index, out double[]? widths))
                {
                    FlowBridge.SetColumnWidths(table, widths, ContentWidth);
                }
            }
        }
        catch (InvalidOperationException)
        {
            // A table left the page since the layout ran: the next run sets the widths.
        }
        finally
        {
            _loading = was;
        }
    }
}
