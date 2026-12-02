using System.Data;
using Observability.Cli.Tui;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using Xunit;

namespace Observability.Cli.Tests;

public class TuiNavigationTests
{
    private static DataTable CreateTestTable(int rowCount)
    {
        var dt = new DataTable();
        dt.Columns.Add("ID", typeof(int));
        dt.Columns.Add("Name", typeof(string));
        for (int i = 0; i < rowCount; i++)
        {
            dt.Rows.Add(i, $"Item {i}");
        }
        return dt;
    }

    [Fact]
    public void VimKeys_J_MovesDownOneRow()
    {
        var table = new TableView();
        var dt = CreateTestTable(5);
        table.Table = new DataTableSource(dt);
        table.SetSelection(0, 0, false, null);

        bool handled = TuiNavigationHelper.HandleVimTableKeys(table, Key.J);
        Assert.True(handled);
        Assert.Equal(1, table.Value?.SelectedCell.Y);
    }

    [Fact]
    public void VimKeys_J_ClampsAtLastRow()
    {
        var table = new TableView();
        var dt = CreateTestTable(3);
        table.Table = new DataTableSource(dt);
        table.SetSelection(0, 2, false, null);

        bool handled = TuiNavigationHelper.HandleVimTableKeys(table, Key.J);
        Assert.True(handled);
        Assert.Equal(2, table.Value?.SelectedCell.Y);
    }

    [Fact]
    public void VimKeys_K_MovesUpOneRow()
    {
        var table = new TableView();
        var dt = CreateTestTable(5);
        table.Table = new DataTableSource(dt);
        table.SetSelection(0, 3, false, null);

        bool handled = TuiNavigationHelper.HandleVimTableKeys(table, Key.K);
        Assert.True(handled);
        Assert.Equal(2, table.Value?.SelectedCell.Y);
    }

    [Fact]
    public void VimKeys_K_ClampsAtZero()
    {
        var table = new TableView();
        var dt = CreateTestTable(5);
        table.Table = new DataTableSource(dt);
        table.SetSelection(0, 0, false, null);

        bool handled = TuiNavigationHelper.HandleVimTableKeys(table, Key.K);
        Assert.True(handled);
        Assert.Equal(0, table.Value?.SelectedCell.Y);
    }

    [Fact]
    public void VimKeys_G_JumpsToFirstRow()
    {
        var table = new TableView();
        var dt = CreateTestTable(10);
        table.Table = new DataTableSource(dt);
        table.SetSelection(0, 7, false, null);

        bool handled = TuiNavigationHelper.HandleVimTableKeys(table, Key.G);
        Assert.True(handled);
        Assert.Equal(0, table.Value?.SelectedCell.Y);
    }

    [Fact]
    public void VimKeys_EmptyTable_ReturnsFalse()
    {
        var table = new TableView();
        var dt = CreateTestTable(0);
        table.Table = new DataTableSource(dt);

        bool handled = TuiNavigationHelper.HandleVimTableKeys(table, Key.J);
        Assert.False(handled);
    }

    [Fact]
    public void PreserveTableSelection_MaintainsSelectedRowAcrossRefresh()
    {
        var table = new TableView();
        var initialDt = CreateTestTable(10);
        TuiNavigationHelper.PreserveTableSelection(table, initialDt);
        table.SetSelection(0, 4, false, null);
        Assert.Equal(4, table.Value?.SelectedCell.Y);

        // Next poll tick arrives with updated data table
        var refreshedDt = CreateTestTable(10);
        TuiNavigationHelper.PreserveTableSelection(table, refreshedDt);

        // Selection should remain at row 4 rather than resetting to 0
        Assert.Equal(4, table.Value?.SelectedCell.Y);
    }

    [Fact]
    public void PreserveTableSelection_ClampsWhenRowCountShrinks()
    {
        var table = new TableView();
        var initialDt = CreateTestTable(10);
        TuiNavigationHelper.PreserveTableSelection(table, initialDt);
        table.SetSelection(0, 8, false, null);

        // Shrunk table with only 3 rows
        var shrunkDt = CreateTestTable(3);
        TuiNavigationHelper.PreserveTableSelection(table, shrunkDt);

        Assert.Equal(2, table.Value?.SelectedCell.Y);
    }

    [Fact]
    public void IsTextInputFocused_DetectsTextFieldInHierarchy()
    {
        var parent = new View { CanFocus = true };
        var table = new TableView { CanFocus = true };
        var textField = new TextField { CanFocus = true };

        parent.Add(table);
        parent.Add(textField);

        // When table has focus, not text input
        table.SetFocus();
        Assert.False(CheckIsTextInputFocused(parent));

        // When text field has focus, returns true
        textField.SetFocus();
        Assert.True(CheckIsTextInputFocused(parent));
    }

    [Fact]
    public void VimKeys_JAndK_ScrollViewportRowOffsetWhenExceedingVisibleRows()
    {
        var table = new CockpitTableView
        {
            X = 0,
            Y = 0,
            Width = 60,
            Height = 8 // 8 total lines minus 2 header lines = 6 visible data rows (rows 0..5)
        };
        var dt = CreateTestTable(40);
        table.Table = new DataTableSource(dt);
        table.SetSelection(0, 0, false, null);
        Assert.Equal(0, table.RowOffset);

        // Press 'j' 12 times -> SelectedRow should be 12 and RowOffset should have scrolled > 0
        for (int i = 0; i < 12; i++)
        {
            Assert.True(TuiNavigationHelper.HandleVimTableKeys(table, Key.J));
        }

        Assert.Equal(12, table.SelectedRow);
        Assert.True(table.RowOffset > 0, $"Expected RowOffset > 0 when SelectedRow=12 in 8-row table, got {table.RowOffset}");

        // Press 'g' -> jumps back to row 0 and resets RowOffset to 0
        Assert.True(TuiNavigationHelper.HandleVimTableKeys(table, Key.G));
        Assert.Equal(0, table.SelectedRow);
        Assert.Equal(0, table.RowOffset);

        // Press Shift+G -> jumps to last row (39) and scrolls RowOffset near the bottom
        Assert.True(TuiNavigationHelper.HandleVimTableKeys(table, Key.G.WithShift));
        Assert.Equal(39, table.SelectedRow);
        Assert.True(table.RowOffset >= 30, $"Expected RowOffset >= 30 when jumping to row 39, got {table.RowOffset}");
    }

    private static bool CheckIsTextInputFocused(View root)
    {
        var cur = root.Focused;
        while (cur != null)
        {
            if (cur is TextField) return true;
            cur = cur.Focused;
        }
        return false;
    }
}
