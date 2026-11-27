using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Documents;
using AccessibleDocWriter.Core.Model;
using Block = System.Windows.Documents.Block;
using Model = AccessibleDocWriter.Core.Model;

namespace AccessibleDocWriter.Editor;

/// <summary>
/// Tables on the page. A table of the document is one of WPF's own table elements: a group of
/// rows for the caption (one cell across the table; only there when the table has a caption) and
/// a group for the rows, each cell holding one paragraph. What is not in the cells (the header
/// column, the width mode, how the columns are set) stays on the table element.
/// </summary>
internal static partial class FlowBridge
{
    /// <summary>Room around a cell's text, in points: the same as in the PDF.</summary>
    private const double CellPadX = 4, CellPadY = 2.5;

    // ── Model to page ────────────────────────────────────────────────────────

    public static Table TableBlock(DocTable source)
    {
        var table = new Table { CellSpacing = 0 };
        var meta = new DocTable { HeaderColumn = source.HeaderColumn, Width = source.Width, Columns = [.. source.Columns] };
        BlockMeta.SetTable(table, meta);
        for (int c = 0; c < meta.ColumnCount; c++)
        {
            table.Columns.Add(new TableColumn());
        }

        var body = new TableRowGroup();
        foreach (var row in source.Rows)
        {
            var line = new TableRow();
            for (int c = 0; c < meta.ColumnCount; c++)
            {
                var paragraph = new Paragraph();
                if (c < row.Count)
                {
                    paragraph.Inlines.AddRange(Inlines(row[c]));
                }

                line.Cells.Add(new TableCell(paragraph));
            }

            body.Rows.Add(line);
        }

        table.RowGroups.Add(body);
        SetCaption(table, source.Caption);
        return table;
    }

    /// <summary>The group of rows that holds the table's caption, or null.</summary>
    private static TableRowGroup? CaptionGroup(Table table) => table.RowGroups.FirstOrDefault(group => BlockMeta.GetCaption(group));

    /// <summary>The caption as it stands above the table; empty for none.</summary>
    public static string CaptionOf(Table table)
    {
        var group = CaptionGroup(table);
        return group is null ? string.Empty : string.Join(" ", group.Rows.SelectMany(r => r.Cells).Select(c => new TextRange(c.ContentStart, c.ContentEnd).Text.Replace("\r", " ").Replace("\n", " ").Trim()).Where(t => t.Length > 0));
    }

    /// <summary>Gives the table a caption, changes it, or takes it away (empty).</summary>
    public static void SetCaption(Table table, string? caption)
    {
        caption = (caption ?? string.Empty).Trim();
        var group = CaptionGroup(table);
        if (caption.Length == 0)
        {
            if (group is not null)
            {
                table.RowGroups.Remove(group);
            }

            return;
        }

        if (group is not null && CaptionOf(table) == caption)
        {
            return;
        }

        if (group is not null)
        {
            table.RowGroups.Remove(group);
        }

        group = new TableRowGroup();
        BlockMeta.SetCaption(group, true);
        var row = new TableRow();
        row.Cells.Add(new TableCell(new Paragraph(new Run(caption))) { ColumnSpan = Math.Max(1, table.Columns.Count) });
        group.Rows.Add(row);
        table.RowGroups.Insert(0, group);
    }

    // ── Page to model ────────────────────────────────────────────────────────

    /// <summary>The table's rows, without the caption's.</summary>
    public static List<TableRow> Rows(Table table) => table.RowGroups.Where(g => !BlockMeta.GetCaption(g)).SelectMany(g => g.Rows).ToList();

    private static DocTable ReadTable(Table table, StyleSheet sheet)
    {
        var meta = BlockMeta.GetTable(table)!;
        var result = new DocTable { Caption = CaptionOf(table), HeaderColumn = meta.HeaderColumn, Width = meta.Width, Columns = [.. meta.Columns] };
        int r = 0;
        foreach (var row in Rows(table))
        {
            var cells = new List<List<Model.Inline>>();
            int c = 0;
            foreach (var cell in row.Cells)
            {
                // A cell holds one text: should it hold several paragraphs (pasted lines), they follow on, a space between.
                var style = r == 0 || (meta.HeaderColumn && c == 0) ? sheet.TableHeader : sheet.TableCell;
                var text = new Model.Block();
                foreach (var (paragraph, _) in Paragraphs(cell.Blocks))
                {
                    if (text.Inlines.Count > 0)
                    {
                        text.Inlines.Add(new Model.Inline(" "));
                    }

                    ReadInlines(paragraph.Inlines, text, style, null, null, null);
                }

                cells.Add(text.Inlines);
                c++;
            }

            result.Rows.Add(cells);
            r++;
        }

        result.Tidy();
        return result;
    }

    // ── Where the cursor is ──────────────────────────────────────────────────

    /// <summary>The table an element or a place in the text lies in, or null.</summary>
    public static Table? TableOf(DependencyObject? at)
    {
        for (; at is not null; at = (at as FrameworkContentElement)?.Parent)
        {
            if (at is Table table && BlockMeta.GetTable(table) is not null)
            {
                return table;
            }
        }

        return null;
    }

    /// <summary>The cell a place in the text lies in, or null. The caption's cell is not one.</summary>
    public static TableCell? CellOf(TextPointer? position)
    {
        for (DependencyObject? at = position?.Parent; at is not null; at = (at as FrameworkContentElement)?.Parent)
        {
            if (at is TableCell cell)
            {
                return cell.Parent is TableRow { Parent: TableRowGroup group } && !BlockMeta.GetCaption(group) && TableOf(cell) is not null ? cell : null;
            }
        }

        return null;
    }

    /// <summary>True when a place in the text lies in a table: in a cell or in the caption.</summary>
    public static bool InTable(TextPointer? position) => TableOf(position?.Parent) is not null;

    /// <summary>The row and column of a cell, counted from 0, in its table's rows.</summary>
    public static (int Row, int Column) PlaceOf(Table table, TableCell cell)
    {
        var rows = Rows(table);
        for (int r = 0; r < rows.Count; r++)
        {
            int c = rows[r].Cells.IndexOf(cell);
            if (c >= 0)
            {
                return (r, c);
            }
        }

        return (0, 0);
    }

    /// <summary>The start of a cell's text; a cell that lost its paragraph gets one.</summary>
    public static TextPointer StartOf(TableCell cell)
    {
        if (cell.Blocks.FirstBlock is not Paragraph paragraph)
        {
            paragraph = new Paragraph();
            cell.Blocks.Add(paragraph);
        }

        return paragraph.ContentStart;
    }

    /// <summary>The start of a row of the table (the caption for row 0 of a table that has one): where a page of the PDF may begin.</summary>
    public static TextPointer RowStart(Table table, int row)
    {
        if (row <= 0 && CaptionGroup(table) is { } caption && caption.Rows.FirstOrDefault()?.Cells.FirstOrDefault() is { } captionCell)
        {
            return StartOf(captionCell);
        }

        var rows = Rows(table);
        return rows.Count == 0 || rows[Math.Clamp(row, 0, rows.Count - 1)].Cells.FirstOrDefault() is not { } cell ? table.ContentStart : StartOf(cell);
    }

    // ── Rows and columns ─────────────────────────────────────────────────────

    /// <summary>Adds an empty row at a place (0 is above the first row; the count of rows is below the last) and returns it.</summary>
    public static TableRow AddRow(Table table, int at)
    {
        var meta = BlockMeta.GetTable(table)!;
        var group = table.RowGroups.FirstOrDefault(g => !BlockMeta.GetCaption(g));
        if (group is null)
        {
            group = new TableRowGroup();
            table.RowGroups.Add(group);
        }

        var row = new TableRow();
        for (int c = 0; c < meta.ColumnCount; c++)
        {
            row.Cells.Add(new TableCell(new Paragraph()));
        }

        group.Rows.Insert(Math.Clamp(at, 0, group.Rows.Count), row);
        return row;
    }

    public static void RemoveRow(Table table, int at)
    {
        var rows = Rows(table);
        if (rows.Count > 1 && at >= 0 && at < rows.Count && rows[at].Parent is TableRowGroup group)
        {
            group.Rows.Remove(rows[at]);
        }
    }

    /// <summary>Adds an empty column at a place (0 is left of the first). False when the table has ten already.</summary>
    public static bool AddColumn(Table table, int at)
    {
        var meta = BlockMeta.GetTable(table)!;
        if (meta.ColumnCount >= DocTable.MostColumns)
        {
            return false;
        }

        at = Math.Clamp(at, 0, meta.ColumnCount);
        meta.Columns.Insert(at, CellAlign.Left);
        foreach (var row in Rows(table))
        {
            row.Cells.Insert(Math.Min(at, row.Cells.Count), new TableCell(new Paragraph()));
        }

        SyncColumns(table, meta, reset: true);
        return true;
    }

    public static void RemoveColumn(Table table, int at)
    {
        var meta = BlockMeta.GetTable(table)!;
        if (meta.ColumnCount <= 1 || at < 0 || at >= meta.ColumnCount)
        {
            return;
        }

        meta.Columns.RemoveAt(at);
        foreach (var row in Rows(table))
        {
            if (at < row.Cells.Count)
            {
                row.Cells.RemoveAt(at);
            }
        }

        SyncColumns(table, meta, reset: true);
    }

    /// <summary>As many column elements as the table has columns; after a column came or went they share the width until the layout has measured them.</summary>
    private static void SyncColumns(Table table, DocTable meta, bool reset)
    {
        while (table.Columns.Count > meta.ColumnCount)
        {
            table.Columns.RemoveAt(table.Columns.Count - 1);
        }

        while (table.Columns.Count < meta.ColumnCount)
        {
            table.Columns.Add(new TableColumn());
        }

        if (reset)
        {
            foreach (var column in table.Columns)
            {
                column.Width = new GridLength(1, GridUnitType.Star);
            }
        }

        if (CaptionGroup(table)?.Rows.FirstOrDefault()?.Cells.FirstOrDefault() is { } caption)
        {
            Set(caption, TableCell.ColumnSpanProperty, Math.Max(1, meta.ColumnCount));
        }
    }

    /// <summary>
    /// A paragraph before a table that begins the text and after one that ends it, and between two
    /// tables: the cursor cannot stand beside a table, only in text. Empty paragraphs are nothing in
    /// the document. Returns true when one was added.
    /// </summary>
    public static bool RoomAroundTables(FlowDocument flow)
    {
        bool added = false;
        foreach (var table in flow.Blocks.OfType<Table>().ToList())
        {
            if (table.PreviousBlock is null or Table)
            {
                flow.Blocks.InsertBefore(table, new Paragraph());
                added = true;
            }

            if (table.NextBlock is null)
            {
                flow.Blocks.InsertAfter(table, new Paragraph());
                added = true;
            }
        }

        return added;
    }

    // ── The look ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Gives the table's columns the widths the layout worked out for them, in points; with none
    /// (the layout has not run) nothing changes. Returns true when a width changed.
    /// </summary>
    public static bool SetColumnWidths(Table table, double[]? widths, double contentWidth)
    {
        if (widths is null || BlockMeta.GetTable(table) is not { } meta || widths.Length != meta.ColumnCount || table.Columns.Count != widths.Length)
        {
            return false;
        }

        bool changed = false;
        for (int c = 0; c < widths.Length; c++)
        {
            double width = Math.Max(4, widths[c] * DipPerPoint);
            var now = table.Columns[c].Width;
            if (!now.IsAbsolute || Math.Abs(now.Value - width) > 0.25)
            {
                table.Columns[c].Width = new GridLength(width);
                changed = true;
            }
        }

        if (changed)
        {
            Set(table, Block.MarginProperty, TableMargin(table, table.Margin.Top, table.Margin.Bottom, contentWidth));
        }

        return changed;
    }

    /// <summary>The table's margin: the space above and below, and at the right what its columns leave of the text's width.</summary>
    private static Thickness TableMargin(Table table, double top, double bottom, double contentWidth)
    {
        double right = 0;
        if (table.Columns.Count > 0 && table.Columns.All(c => c.Width.IsAbsolute))
        {
            right = Math.Max(0, contentWidth - table.Columns.Sum(c => c.Width.Value));
        }

        return new Thickness(0, top, right < 0.5 ? 0 : right, bottom);
    }

    private static void RestyleTable(Table table, DocTable meta, StyleSheet sheet, double contentWidth)
    {
        SyncColumns(table, meta, reset: table.Columns.Count != meta.ColumnCount);
        Set(table, Table.CellSpacingProperty, 0.0);
        var caption = CaptionGroup(table);
        Set(table, Block.MarginProperty, TableMargin(table,
            (caption is null ? sheet.TableCell.SpaceBefore : sheet.TableCaption.SpaceBefore) * DipPerPoint, sheet.TableCell.SpaceAfter * DipPerPoint, contentWidth));

        void Cell(TableCell target, TextStyle style, Thickness room, TextAlignment alignment)
        {
            Set(target, TableCell.PaddingProperty, room);
            Set(target, TableCell.RowSpanProperty, 1);
            foreach (var inner in target.Blocks.ToList())
            {
                if (inner is not Paragraph paragraph)
                {
                    continue;
                }

                BlockMeta.SetKind(paragraph, BlockKind.Paragraph);
                Text(paragraph, style, sheet, new Thickness(0));
                if (pageLanguage is not null)
                {
                    Set(paragraph, FrameworkContentElement.LanguageProperty, pageLanguage);
                }

                Set(paragraph, Block.TextAlignmentProperty, alignment);
                Set(paragraph, Paragraph.TextIndentProperty, 0.0);
                RestyleInlines(paragraph.Inlines, sheet);
            }
        }

        if (caption is not null)
        {
            foreach (var above in caption.Rows.SelectMany(line => line.Cells).ToList())
            {
                Cell(above, sheet.TableCaption, new Thickness(0, 0, 0, sheet.TableCaption.SpaceAfter * DipPerPoint), TextAlignment.Left);
                Set(above, TableCell.BackgroundProperty, null);
                Set(above, TableCell.BorderThicknessProperty, new Thickness(0));
            }
        }

        var padding = new Thickness(CellPadX * DipPerPoint, CellPadY * DipPerPoint, CellPadX * DipPerPoint, CellPadY * DipPerPoint);
        int r = 0;
        foreach (var row in Rows(table))
        {
            // A row that lost or gained cells (it cannot by typing) is made as long as the table is wide.
            while (row.Cells.Count < meta.ColumnCount)
            {
                row.Cells.Add(new TableCell(new Paragraph()));
            }

            for (int c = 0; c < row.Cells.Count; c++)
            {
                var cell = row.Cells[c];
                bool header = r == 0 || (meta.HeaderColumn && c == 0);
                var align = c < meta.ColumnCount ? meta.Columns[c] : CellAlign.Left;
                if (cell.Blocks.Count == 0)
                {
                    cell.Blocks.Add(new Paragraph());
                }

                Cell(cell, header ? sheet.TableHeader : sheet.TableCell, padding,
                    align switch { CellAlign.Center => TextAlignment.Center, CellAlign.Right => TextAlignment.Right, _ => TextAlignment.Left });
                Set(cell, TableCell.ColumnSpanProperty, 1);
                Set(cell, TableCell.BackgroundProperty, Paper.Fill(header ? sheet.TableHeaderBackground : sheet.TableCellBackground));
                Set(cell, TableCell.BorderThicknessProperty, new Thickness(0, 0, 0, (r == 0 ? 1.0 : 0.5) * DipPerPoint));
                Set(cell, TableCell.BorderBrushProperty, r == 0 ? Paper.Text(sheet.TableHeader.Color) : Paper.TableLine);
            }

            r++;
        }
    }
}
