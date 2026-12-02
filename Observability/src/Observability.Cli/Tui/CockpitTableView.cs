using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Observability.Cli.Tui;

/// <summary>
/// Modern, keyboard-first TableView that fills its parent container by default and disables
/// Terminal.Gui's type-ahead CollectionNavigator so single-key hotkeys always bubble cleanly.
/// </summary>
public sealed class CockpitTableView : TableView
{
    public int SelectedRow => Value?.SelectedCell.Y ?? 0;

    public CockpitTableView()
    {
        Width = Dim.Fill();
        Height = Dim.Fill();
        CanFocus = true;
        FullRowSelect = true;
        CollectionNavigator = null;

        Style.AlwaysShowHeaders = true;
        Style.ShowHorizontalHeaderOverline = false;
        Style.ShowHorizontalHeaderUnderline = true;
        Style.ShowVerticalCellLines = true;
        Style.ShowVerticalHeaderLines = true;
        Style.ExpandLastColumn = true;
        Style.SmoothHorizontalScrolling = true;

        SetScheme(CockpitTheme.UnfocusedTableScheme);

        HasFocusChanged += (s, e) =>
        {
            SetScheme(HasFocus ? CockpitTheme.FocusedTableScheme : CockpitTheme.UnfocusedTableScheme);
        };
    }

    /// <summary>
    /// Locks non-final column widths so live 250ms table refreshes never cause horizontal column jitter,
    /// and optionally attaches per-column semantic color schemes.
    /// </summary>
    public void ConfigureColumns(params (int Width, CellColorGetterDelegate? ColorGetter)[] columns)
    {
        for (int i = 0; i < columns.Length; i++)
        {
            var colStyle = Style.GetOrCreateColumnStyle(i);
            if (columns[i].Width > 0)
            {
                colStyle.MinWidth = columns[i].Width;
                colStyle.MaxWidth = columns[i].Width;
                colStyle.MinAcceptableWidth = columns[i].Width;
            }
            if (columns[i].ColorGetter != null)
            {
                colStyle.ColorGetter = columns[i].ColorGetter;
            }
        }
    }

    protected override bool OnKeyDown(Key a)
    {
        // Let Tab, Shift+Tab, and Space always bubble up to the CockpitWindow
        if (a == Key.Tab || a == Key.Tab.WithShift || a == Key.Space)
        {
            return false;
        }

        // Never trap keys when the table is empty
        if (Table == null || Table.Rows <= 0 || Table.Columns <= 0)
        {
            return false;
        }

        if (TuiNavigationHelper.HandleVimTableKeys(this, a))
        {
            return true;
        }

        return base.OnKeyDown(a);
    }

    protected override bool OnKeyDownNotHandled(Key a)
    {
        // Never allow TableCollectionNavigator to swallow single-key hotkeys
        return false;
    }
}
