using System.Data;
using Terminal.Gui.Input;
using Terminal.Gui.Views;

namespace Observability.Cli.Tui;

public static class TuiNavigationHelper
{
    public static bool HandleVimTableKeys(TableView table, Key key)
    {
        if (table.Table == null || table.Table.Rows == 0) return false;

        int rowCount = table.Table.Rows;
        int curRow = Math.Clamp(table.Value?.SelectedCell.Y ?? 0, 0, rowCount - 1);
        int curCol = Math.Clamp(table.Value?.SelectedCell.X ?? 0, 0, Math.Max(0, table.Table.Columns - 1));

        // j -> down 1 row
        if (key == Key.J)
        {
            int nextRow = Math.Clamp(curRow + 1, 0, rowCount - 1);
            MoveSelectionAndScroll(table, curCol, nextRow);
            return true;
        }

        // k -> up 1 row
        if (key == Key.K)
        {
            int prevRow = Math.Clamp(curRow - 1, 0, rowCount - 1);
            MoveSelectionAndScroll(table, curCol, prevRow);
            return true;
        }

        // Shift+G or End -> jump to last row
        if ((key == Key.G && key.IsShift) || key == Key.G.WithShift || key == Key.End)
        {
            MoveSelectionAndScroll(table, curCol, rowCount - 1);
            return true;
        }

        // g or Home -> jump to first row
        if (key == Key.G || key == Key.Home)
        {
            table.RowOffset = 0;
            MoveSelectionAndScroll(table, curCol, 0);
            return true;
        }

        // Ctrl+D or PageDown -> half-page down
        if (key == Key.D.WithCtrl || key == Key.PageDown)
        {
            int step = Math.Max(5, (table.Viewport.Height > 2 ? table.Viewport.Height - 2 : 10) / 2);
            int nextRow = Math.Clamp(curRow + step, 0, rowCount - 1);
            MoveSelectionAndScroll(table, curCol, nextRow);
            return true;
        }

        // Ctrl+U or PageUp -> half-page up
        if (key == Key.U.WithCtrl || key == Key.PageUp)
        {
            int step = Math.Max(5, (table.Viewport.Height > 2 ? table.Viewport.Height - 2 : 10) / 2);
            int prevRow = Math.Clamp(curRow - step, 0, rowCount - 1);
            MoveSelectionAndScroll(table, curCol, prevRow);
            return true;
        }

        return false;
    }

    public static void MoveSelectionAndScroll(TableView table, int col, int targetRow)
    {
        if (table.Table == null || table.Table.Rows <= 0) return;

        int clampedRow = Math.Clamp(targetRow, 0, table.Table.Rows - 1);
        int clampedCol = Math.Clamp(col, 0, Math.Max(0, table.Table.Columns - 1));

        table.SetSelection(clampedCol, clampedRow, false, null);

        int headerLines = (table.Style.AlwaysShowHeaders ? 1 : 0)
                          + (table.Style.ShowHorizontalHeaderOverline ? 1 : 0)
                          + (table.Style.ShowHorizontalHeaderUnderline ? 1 : 0);
        int viewportHeight = table.Viewport.Height > 0 ? table.Viewport.Height : table.Frame.Height;
        int visibleRows = Math.Max(1, viewportHeight - headerLines);

        if (clampedRow < table.RowOffset)
        {
            table.RowOffset = clampedRow;
        }
        else if (clampedRow >= table.RowOffset + visibleRows)
        {
            table.RowOffset = Math.Max(0, clampedRow - visibleRows + 1);
        }

        table.EnsureValidScrollOffsets();
        table.SetNeedsDraw();
    }

    public static void PreserveTableSelection(TableView table, DataTable dt, int? overrideSelectedRow = null)
    {
        table.CollectionNavigator = null;

        if (!overrideSelectedRow.HasValue && IsTableUnchanged(table.Table, dt))
        {
            return;
        }

        int prevRow = overrideSelectedRow ?? (table.Value?.SelectedCell.Y ?? 0);
        int prevCol = table.Value?.SelectedCell.X ?? 0;
        int prevRowOffset = table.RowOffset;
        int prevColOffset = table.ColumnOffset;

        table.Table = new DataTableSource(dt);
        table.CollectionNavigator = null;

        if (dt.Rows.Count > 0)
        {
            int clampedRow = Math.Clamp(prevRow, 0, dt.Rows.Count - 1);
            int clampedCol = Math.Clamp(prevCol, 0, Math.Max(0, dt.Columns.Count - 1));
            table.SetSelection(clampedCol, clampedRow, false, null);
            table.RowOffset = Math.Clamp(prevRowOffset, 0, dt.Rows.Count - 1);
            table.ColumnOffset = Math.Clamp(prevColOffset, 0, Math.Max(0, dt.Columns.Count - 1));
            MoveSelectionAndScroll(table, clampedCol, clampedRow);
        }

        table.SetNeedsDraw();
    }

    private static bool IsTableUnchanged(ITableSource? current, DataTable next)
    {
        if (current == null) return false;
        if (current.Rows != next.Rows.Count || current.Columns != next.Columns.Count) return false;

        for (int c = 0; c < next.Columns.Count; c++)
        {
            if (!string.Equals(current.ColumnNames[c], next.Columns[c].ColumnName, StringComparison.Ordinal))
            {
                return false;
            }
        }

        for (int r = 0; r < next.Rows.Count; r++)
        {
            var nextRow = next.Rows[r];
            for (int c = 0; c < next.Columns.Count; c++)
            {
                string curVal = current[r, c]?.ToString() ?? string.Empty;
                string nxtVal = nextRow[c]?.ToString() ?? string.Empty;
                if (!string.Equals(curVal, nxtVal, StringComparison.Ordinal))
                {
                    return false;
                }
            }
        }

        return true;
    }
}
