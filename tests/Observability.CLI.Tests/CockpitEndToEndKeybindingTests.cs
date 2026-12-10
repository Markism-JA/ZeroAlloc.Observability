using Observability.Cli.Commands.Common;
using Observability.Cli.Configuration;
using Observability.Cli.Tui;
using Observability.Cli.Tui.State;
using Observability.Cli.Tui.Tabs;
using Observability.Core;
using Terminal.Gui.App;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Terminal.Gui.Views;
using Xunit;

namespace Observability.Cli.Tests;

public sealed class CockpitEndToEndKeybindingTests
{
    private static (IApplication App, ObservabilityContext Context, CockpitTuiState State, CockpitWindow Window) CreateCockpitSession(bool seedMock = true)
    {
        var config = new ObsConfig();
        var ctx = new ObservabilityContext(config, null, DriverManifestRepository.Empty, null, false, isMockMode: true);
        var state = new CockpitTuiState();

        if (seedMock)
        {
            var mock = new CockpitMockDataProvider();
            mock.SeedInitialState(state, ctx);
        }

        var app = Application.Create();
        app.Init(DriverRegistry.Names.ANSI);
        var win = new CockpitWindow(app, ctx, state);
        app.Begin(win);
        return (app, ctx, state, win);
    }

    [Fact]
    public void Startup_FocusesPrimaryTopologyNodesTable()
    {
        var (app, ctx, state, win) = CreateCockpitSession();
        try
        {
            Assert.Equal(CockpitTabType.Topology, state.ActiveTab);
            Assert.NotNull(win.MostFocused);
            var focusedTable = Assert.IsType<CockpitTableView>(win.MostFocused);
            Assert.Equal(0, focusedTable.SelectedRow);
        }
        finally
        {
            app.Dispose();
            ctx.Dispose();
        }
    }

    [Fact]
    public void TopologyTab_VimRowNavigation_J_K_G_ShiftG_MovesRowSelection()
    {
        var (app, ctx, state, win) = CreateCockpitSession();
        try
        {
            var nodesTable = Assert.IsType<CockpitTableView>(win.MostFocused);
            Assert.Equal(0, nodesTable.SelectedRow);

            // Press 'j' -> moves to row 1
            app.Keyboard.RaiseKeyDownEvent(Key.J);
            Assert.Equal(1, nodesTable.SelectedRow);

            // Press 'G' (Shift+G) -> jumps to last row (row 2 for 3 mock nodes)
            app.Keyboard.RaiseKeyDownEvent(Key.G.WithShift);
            Assert.Equal(2, nodesTable.SelectedRow);

            // Press 'k' -> moves up to row 1
            app.Keyboard.RaiseKeyDownEvent(Key.K);
            Assert.Equal(1, nodesTable.SelectedRow);

            // Press 'g' -> jumps to first row (0)
            app.Keyboard.RaiseKeyDownEvent(Key.G);
            Assert.Equal(0, nodesTable.SelectedRow);
        }
        finally
        {
            app.Dispose();
            ctx.Dispose();
        }
    }

    [Fact]
    public void TopologyTab_PaneCycling_Tab_ShiftTab_H_L_CyclesAllFourPanes()
    {
        var (app, ctx, state, win) = CreateCockpitSession();
        try
        {
            var pane1 = win.MostFocused;
            Assert.NotNull(pane1);

            // Tab -> pane 2 (Transitions)
            app.Keyboard.RaiseKeyDownEvent(Key.Tab);
            var pane2 = win.MostFocused;
            Assert.NotNull(pane2);
            Assert.NotSame(pane1, pane2);

            // Tab -> pane 3 (Partitions)
            app.Keyboard.RaiseKeyDownEvent(Key.Tab);
            var pane3 = win.MostFocused;
            Assert.NotNull(pane3);
            Assert.NotSame(pane2, pane3);

            // l -> pane 4 (Highways)
            app.Keyboard.RaiseKeyDownEvent(Key.L);
            var pane4 = win.MostFocused;
            Assert.NotNull(pane4);
            Assert.NotSame(pane3, pane4);

            // l -> wraps back to pane 1 (Nodes)
            app.Keyboard.RaiseKeyDownEvent(Key.L);
            Assert.Same(pane1, win.MostFocused);

            // h -> moves backward to pane 4 (Highways)
            app.Keyboard.RaiseKeyDownEvent(Key.H);
            Assert.Same(pane4, win.MostFocused);
        }
        finally
        {
            app.Dispose();
            ctx.Dispose();
        }
    }

    [Fact]
    public void WorkspaceSwitching_NumberKeys_And_Brackets_WorkOnPopulatedAndEmptyTables()
    {
        var (app, ctx, state, win) = CreateCockpitSession();
        try
        {
            // Press '2' -> Events tab
            app.Keyboard.RaiseKeyDownEvent(Key.D2);
            Assert.Equal(CockpitTabType.Events, state.ActiveTab);
            Assert.IsType<CockpitTableView>(win.MostFocused);

            // Clear events so table is completely empty, then press '3' -> Metrics tab
            app.Keyboard.RaiseKeyDownEvent(Key.C);
            Assert.Empty(state.EventsBuffer);

            app.Keyboard.RaiseKeyDownEvent(Key.D3);
            Assert.Equal(CockpitTabType.Metrics, state.ActiveTab);
            Assert.IsType<CockpitTableView>(win.MostFocused);

            // Press '4' -> Egress tab
            app.Keyboard.RaiseKeyDownEvent(Key.D4);
            Assert.Equal(CockpitTabType.EgressAndDrivers, state.ActiveTab);
            Assert.IsType<CockpitTableView>(win.MostFocused);

            // Press '5' -> Control RPC tab
            app.Keyboard.RaiseKeyDownEvent(Key.D5);
            Assert.Equal(CockpitTabType.ControlRpc, state.ActiveTab);
            Assert.IsType<CockpitTableView>(win.MostFocused);

            // Press ']' -> wraps to Topology (1)
            app.Keyboard.RaiseKeyDownEvent((Key)']');
            Assert.Equal(CockpitTabType.Topology, state.ActiveTab);

            // Press '[' -> wraps backward to Control RPC (5)
            app.Keyboard.RaiseKeyDownEvent((Key)'[');
            Assert.Equal(CockpitTabType.ControlRpc, state.ActiveTab);
        }
        finally
        {
            app.Dispose();
            ctx.Dispose();
        }
    }

    [Fact]
    public void EventsTab_SlashFocusesGrep_AllowsTypingHotkeysWithoutTriggeringGlobalActions_AndEscReturnsToTable()
    {
        var (app, ctx, state, win) = CreateCockpitSession();
        try
        {
            // Press '/' from Topology tab -> switches to Events tab and focuses grep TextField
            app.Keyboard.RaiseKeyDownEvent((Key)'/');
            Assert.Equal(CockpitTabType.Events, state.ActiveTab);
            var grepField = Assert.IsType<TextField>(win.MostFocused);

            // Type characters that are otherwise global hotkeys ('h', '2', ' ')
            app.Keyboard.RaiseKeyDownEvent(Key.H);
            app.Keyboard.RaiseKeyDownEvent(Key.D2);
            app.Keyboard.RaiseKeyDownEvent(Key.Space);

            // Verify we did NOT switch tabs, toggle history, or pause!
            Assert.Equal(CockpitTabType.Events, state.ActiveTab);
            Assert.False(state.IsHistoricalMode);
            Assert.False(state.IsPaused);
            Assert.Equal("h2 ", state.DynamicGrepPattern);
            Assert.Equal("h2 ", grepField.Text);

            // Press Esc -> returns focus to Events table
            app.Keyboard.RaiseKeyDownEvent(Key.Esc);
            Assert.IsType<CockpitTableView>(win.MostFocused);

            // Now pressing Space pauses the stream!
            app.Keyboard.RaiseKeyDownEvent(Key.Space);
            Assert.True(state.IsPaused);
        }
        finally
        {
            app.Dispose();
            ctx.Dispose();
        }
    }

    [Fact]
    public void EventsTab_Hotkeys_CycleMinSeverity_ToggleCase_ToggleInvert_ToggleHistory_And_NodeIsolation()
    {
        var (app, ctx, state, win) = CreateCockpitSession();
        try
        {
            // Select Node 1 and press 'n' to isolate Node 1
            app.Keyboard.RaiseKeyDownEvent(Key.N);
            Assert.Equal((ushort)1, state.IsolatedNodeId);

            // Switch to Events tab ('2')
            app.Keyboard.RaiseKeyDownEvent(Key.D2);
            Assert.Equal(DiagnosticLevel.Trace, state.FilterMinLevel);

            // Press 'l' to cycle minimum severity level: Trace -> Debug -> Info
            app.Keyboard.RaiseKeyDownEvent(Key.L);
            Assert.Equal(DiagnosticLevel.Debug, state.FilterMinLevel);
            app.Keyboard.RaiseKeyDownEvent(Key.L);
            Assert.Equal(DiagnosticLevel.Info, state.FilterMinLevel);

            // Press 'i' to toggle GrepIgnoreCase
            Assert.True(state.GrepIgnoreCase);
            app.Keyboard.RaiseKeyDownEvent(Key.I);
            Assert.False(state.GrepIgnoreCase);

            // Press 'v' to toggle GrepInvertMatch
            Assert.False(state.GrepInvertMatch);
            app.Keyboard.RaiseKeyDownEvent(Key.V);
            Assert.True(state.GrepInvertMatch);

            // Press 'r' to toggle Historical Reverse Scan mode
            Assert.False(state.IsHistoricalMode);
            app.Keyboard.RaiseKeyDownEvent(Key.R);
            Assert.True(state.IsHistoricalMode);
            Assert.True(state.HistoricalScanRequested);

            // Press 'n' again to clear node isolation
            app.Keyboard.RaiseKeyDownEvent(Key.N);
            Assert.Null(state.IsolatedNodeId);
        }
        finally
        {
            app.Dispose();
            ctx.Dispose();
        }
    }

    [Fact]
    public void EgressTab_Hotkeys_ToggleErrorsOnly_And_DriversOnlyWithTraffic()
    {
        var (app, ctx, state, win) = CreateCockpitSession();
        try
        {
            app.Keyboard.RaiseKeyDownEvent(Key.D4);
            Assert.Equal(CockpitTabType.EgressAndDrivers, state.ActiveTab);

            Assert.False(state.ErrorsOnlyDaemonEvents);
            app.Keyboard.RaiseKeyDownEvent(Key.E);
            Assert.True(state.ErrorsOnlyDaemonEvents);

            Assert.False(state.DriversOnlyWithTraffic);
            app.Keyboard.RaiseKeyDownEvent(Key.T);
            Assert.True(state.DriversOnlyWithTraffic);
        }
        finally
        {
            app.Dispose();
            ctx.Dispose();
        }
    }

    [Fact]
    public void ControlTab_KeyboardWorkflow_CyclesThroughInputsAndDispatchesSetLevelViaEnter()
    {
        var (app, ctx, state, win) = CreateCockpitSession();
        try
        {
            app.Keyboard.RaiseKeyDownEvent(Key.D5);
            Assert.Equal(CockpitTabType.ControlRpc, state.ActiveTab);
            Assert.IsType<CockpitTableView>(win.MostFocused);

            // Tab -> Interactive ControlDeckView (Pane B)
            app.Keyboard.RaiseKeyDownEvent(Key.Tab);
            Assert.IsType<Observability.Cli.Tui.Tabs.ControlTab.ControlDeckView>(win.MostFocused);

            // Default level is Info; press 'h' (or Left) once to select Debug without any string input box
            app.Keyboard.RaiseKeyDownEvent(Key.H);

            int prevAuditCount = state.AuditLog.Count;

            // Press Enter -> dispatches mock SetGlobalLevel(Debug) RPC
            app.Keyboard.RaiseKeyDownEvent(Key.Enter);

            Assert.Equal(prevAuditCount + 1, state.AuditLog.Count);
            Assert.Equal("SetGlobalLevel(Debug)", state.AuditLog[0].Operation);
            Assert.Equal(DiagnosticLevel.Debug, state.NodeControlStates[1].ActiveLevel);

            // Press 'x' -> dispatches ClearOverrides(Hwy=0)
            app.Keyboard.RaiseKeyDownEvent(Key.X);
            Assert.Equal(prevAuditCount + 2, state.AuditLog.Count);
            Assert.Equal("ClearOverrides(Hwy=0)", state.AuditLog[0].Operation);

            // Press 'u' -> dispatches QueryState(0x13)
            app.Keyboard.RaiseKeyDownEvent(Key.U);
            Assert.Equal(prevAuditCount + 3, state.AuditLog.Count);
            Assert.Equal("QueryState(0x13)", state.AuditLog[0].Operation);
        }
        finally
        {
            app.Dispose();
            ctx.Dispose();
        }
    }

    [Fact]
    public void EventsTab_RendersFullUtcDateColumn_And_ScrollLocksOnDownwardNavigation()
    {
        var (app, ctx, state, win) = CreateCockpitSession();
        try
        {
            app.Keyboard.RaiseKeyDownEvent(Key.D2);
            win.RefreshCurrentTab();
            app.LayoutAndDraw();

            var eventsTable = Assert.IsType<CockpitTableView>(win.MostFocused);
            Assert.NotNull(eventsTable.Table);
            Assert.Equal("TIMESTAMP (UTC)", eventsTable.Table.ColumnNames[0]);

            string firstCell = eventsTable.Table[0, 0]?.ToString() ?? "";
            // Verify yyyy-MM-dd HH:mm:ss.fff format (e.g. "2026-10-26 05:51:12.345")
            Assert.Matches(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3}$", firstCell);

            // Scroll down 10 rows using 'j' and verify viewport RowOffset scrolls and selection anchors
            for (int i = 0; i < 10; i++)
            {
                app.Keyboard.RaiseKeyDownEvent(Key.J);
            }
            Assert.Equal(10, eventsTable.SelectedRow);
            string anchoredTimestamp = eventsTable.Table[10, 0]?.ToString() ?? "";

            // Emit a new live event and refresh -> scroll-locked selection should move to row 11 to stay on the same event!
            state.AddEvent(new Observability.Core.Events.EventEnvelope
            {
                TimestampNs = (DateTime.UtcNow.Ticks - DateTime.UnixEpoch.Ticks) * 100L + 999_999_999L,
                NodeId = 1,
                HighwayId = 0,
                Level = (byte)DiagnosticLevel.Info,
                TemplateId = 0x100,
                Arg0 = 424242,
                Arg1 = 1
            });
            win.RefreshCurrentTab();

            Assert.Equal(11, eventsTable.SelectedRow);
            Assert.Equal(anchoredTimestamp, eventsTable.Table[eventsTable.SelectedRow, 0]?.ToString());
        }
        finally
        {
            app.Dispose();
            ctx.Dispose();
        }
    }

    [Fact]
    public void NodeDetailDialog_SupportsKeyboardNavigation_And_TabPaneSwitching()
    {
        var (app, ctx, state, win) = CreateCockpitSession();
        try
        {
            var dlg = new Observability.Cli.Tui.Modals.NodeDetailDialog(ctx, 1, state);
            app.Begin(dlg);
            app.LayoutAndDraw();

            Assert.NotNull(dlg.PartitionsTable);
            Assert.NotNull(dlg.HighwaysTable);
            Assert.True(dlg.PartitionsTable.HasFocus);
            Assert.Equal(0, dlg.PartitionsTable.SelectedRow);

            // Press 'j' twice -> navigates rows in PartitionsTable
            app.Keyboard.RaiseKeyDownEvent(Key.J);
            app.Keyboard.RaiseKeyDownEvent(Key.J);
            Assert.Equal(2, dlg.PartitionsTable.SelectedRow);

            // Press 'Tab' -> switches focus to HighwaysTable
            app.Keyboard.RaiseKeyDownEvent(Key.Tab);
            Assert.True(dlg.HighwaysTable.HasFocus);
            Assert.Equal(0, dlg.HighwaysTable.SelectedRow);

            // Press 'j' -> navigates rows in HighwaysTable
            app.Keyboard.RaiseKeyDownEvent(Key.J);
            Assert.Equal(1, dlg.HighwaysTable.SelectedRow);
        }
        finally
        {
            app.Dispose();
            ctx.Dispose();
        }
    }

    [Fact]
    public void AllTabs_RenderNonEmptyTablesWithPositiveDimensions()
    {
        var (app, ctx, state, win) = CreateCockpitSession();
        try
        {
            Key[] tabKeys = [Key.D1, Key.D2, Key.D3, Key.D4, Key.D5];
            foreach (var tabKey in tabKeys)
            {
                app.Keyboard.RaiseKeyDownEvent(tabKey);
                win.RefreshCurrentTab();
                app.LayoutAndDraw();

                var visibleTables = FindVisibleTables(win).ToList();
                Assert.NotEmpty(visibleTables);

                foreach (var table in visibleTables)
                {
                    Assert.True(table.Frame.Width > 20, $"Table in tab {state.ActiveTab} had width {table.Frame.Width}");
                    Assert.True(table.Frame.Height >= 2, $"Table in tab {state.ActiveTab} had height {table.Frame.Height}");
                    Assert.NotNull(table.Table);
                    Assert.True(table.Table.Rows > 0, $"Table in tab {state.ActiveTab} had 0 rows");

                    // Verify non-final columns have locked MinWidth == MaxWidth so Pane B & all tables never jitter
                    for (int c = 0; c < table.Table.Columns - 1; c++)
                    {
                        var colStyle = table.Style.GetColumnStyleIfAny(c);
                        Assert.NotNull(colStyle);
                        Assert.True(colStyle.MinWidth > 0, $"Tab {state.ActiveTab} col {c} had MinWidth={colStyle.MinWidth}");
                        Assert.Equal(colStyle.MinWidth, colStyle.MaxWidth);
                    }
                }
            }
        }
        finally
        {
            app.Dispose();
            ctx.Dispose();
        }
    }

    [Fact]
    public void EventsTab_SeverityColumn_HasColorGetter_And_DistinctSemanticSchemes()
    {
        var (app, ctx, state, win) = CreateCockpitSession();
        try
        {
            app.Keyboard.RaiseKeyDownEvent(Key.D2);
            win.RefreshCurrentTab();
            app.LayoutAndDraw();

            var eventsTable = Assert.IsType<CockpitTableView>(win.MostFocused);
            var levelColStyle = eventsTable.Style.GetColumnStyleIfAny(2);
            Assert.NotNull(levelColStyle);
            Assert.NotNull(levelColStyle.ColorGetter);

            Assert.Same(CockpitTheme.SeverityCriticalScheme, CockpitTheme.GetSeverityCellScheme(CockpitTheme.FormatSeverityBadge(DiagnosticLevel.Critical)));
            Assert.Same(CockpitTheme.SeverityErrorScheme, CockpitTheme.GetSeverityCellScheme(CockpitTheme.FormatSeverityBadge(DiagnosticLevel.Error)));
            Assert.Same(CockpitTheme.SeverityWarningScheme, CockpitTheme.GetSeverityCellScheme(CockpitTheme.FormatSeverityBadge(DiagnosticLevel.Warning)));
            Assert.Same(CockpitTheme.SeverityInfoScheme, CockpitTheme.GetSeverityCellScheme(CockpitTheme.FormatSeverityBadge(DiagnosticLevel.Info)));
            Assert.Same(CockpitTheme.SeverityDebugScheme, CockpitTheme.GetSeverityCellScheme(CockpitTheme.FormatSeverityBadge(DiagnosticLevel.Debug)));
            Assert.Same(CockpitTheme.SeverityTraceScheme, CockpitTheme.GetSeverityCellScheme(CockpitTheme.FormatSeverityBadge(DiagnosticLevel.Trace)));
        }
        finally
        {
            app.Dispose();
            ctx.Dispose();
        }
    }

    [Fact]
    public void EventFilterDialog_TargetsSpecifics_ParsesUiPrefixes_SupportsExactLevelMode_And_InvertsTier1()
    {
        var (app, ctx, state, win) = CreateCockpitSession();
        try
        {
            // 1. UI Prefix Parsing ("N01", "H02", "TID:257")
            Assert.Equal((ushort)1, Observability.Cli.Tui.Modals.EventFilterDialog.ParseNodeId("N01"));
            Assert.Equal((ushort)2, Observability.Cli.Tui.Modals.EventFilterDialog.ParseNodeId("Node 2"));
            Assert.Null(Observability.Cli.Tui.Modals.EventFilterDialog.ParseNodeId("*"));

            Assert.Equal((byte)2, Observability.Cli.Tui.Modals.EventFilterDialog.ParseHighwayId("H02"));
            Assert.Equal((byte)1, Observability.Cli.Tui.Modals.EventFilterDialog.ParseHighwayId("Hwy 1"));
            Assert.Null(Observability.Cli.Tui.Modals.EventFilterDialog.ParseHighwayId("*"));

            Assert.Equal(257u, Observability.Cli.Tui.Modals.EventFilterDialog.ParseTemplateId("TID:257", ctx));
            Assert.Equal(0x101u, Observability.Cli.Tui.Modals.EventFilterDialog.ParseTemplateId("0x101", ctx));

            // 2. Exact Severity Level Mode (== Debug only) via EventFilterDialog
            app.Keyboard.RaiseKeyDownEvent(Key.D2);
            var dlg = new Observability.Cli.Tui.Modals.EventFilterDialog(state, ctx);
            dlg.SelectSeverityPill(DiagnosticLevel.Debug, exactOnly: true);
            dlg.ApplyAndClose();

            Assert.Equal(DiagnosticLevel.Debug, state.FilterMinLevel);
            Assert.Equal(DiagnosticLevel.Debug, state.FilterMaxLevel);
            Assert.True(state.FilterRefreshRequested);

            win.RefreshCurrentTab();
            var eventsTable = Assert.IsType<CockpitTableView>(win.MostFocused);
            Assert.NotNull(eventsTable.Table);
            Assert.True(eventsTable.Table.Rows > 0);
            for (int r = 0; r < eventsTable.Table.Rows; r++)
            {
                Assert.Equal("◆ DEBUG", eventsTable.Table[r, 2]?.ToString());
            }

            // 3. InvertMatch inverts Tier-1 filter even when DynamicGrepPattern is empty
            state.GrepInvertMatch = true;
            win.RefreshCurrentTab();
            Assert.True(eventsTable.Table.Rows > 0);
            for (int r = 0; r < eventsTable.Table.Rows; r++)
            {
                Assert.NotEqual("◆ DEBUG", eventsTable.Table[r, 2]?.ToString());
            }
        }
        finally
        {
            app.Dispose();
            ctx.Dispose();
        }
    }

    private static IEnumerable<CockpitTableView> FindVisibleTables(Terminal.Gui.ViewBase.View root)
    {
        foreach (var sub in root.SubViews)
        {
            if (!sub.Visible) continue;
            if (sub is CockpitTableView table)
            {
                yield return table;
            }
            else
            {
                foreach (var nested in FindVisibleTables(sub))
                {
                    yield return nested;
                }
            }
        }
    }
}
