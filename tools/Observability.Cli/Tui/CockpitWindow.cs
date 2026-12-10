using Observability.Cli.Commands.Common;
using Observability.Cli.Tui.Modals;
using Observability.Cli.Tui.State;
using Observability.Cli.Tui.Tabs;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Observability.Cli.Tui;

public sealed class CockpitWindow : Window
{
    private readonly IApplication _app;
    private readonly ObservabilityContext _obsContext;
    private readonly CockpitTuiState _state;

    private readonly View _tabBarContainer;
    private readonly Label _statusBanner;
    private readonly View _contentContainer;
    private readonly Label _footerBar;

    private readonly TopologyTab _topologyTab;
    private readonly EventsTab _eventsTab;
    private readonly MetricsTab _metricsTab;
    private readonly EgressTab _egressTab;
    private readonly ControlTab _controlTab;

    private readonly Button[] _tabButtons;

    public CockpitWindow(IApplication app, ObservabilityContext obsContext, CockpitTuiState state)
    {
        _app = app;
        _obsContext = obsContext;
        _state = state;

        Title = "OBSERVABILITY CLUSTER COCKPIT";
        Width = Dim.Fill();
        Height = Dim.Fill();
        CanFocus = true;
        SetScheme(CockpitTheme.WindowScheme);

        // 1. Top Navigation Bar (Tabs)
        _tabBarContainer = new View
        {
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = 1,
            CanFocus = false
        };

        var btnTopology = new Button { Text = "  1:Topology  ", X = 0, Y = 0, CanFocus = false, ShadowStyle = ShadowStyles.None, NoDecorations = true, NoPadding = true };
        var btnEvents = new Button { Text = "  2:Events  ", X = Pos.Right(btnTopology) + 1, Y = 0, CanFocus = false, ShadowStyle = ShadowStyles.None, NoDecorations = true, NoPadding = true };
        var btnMetrics = new Button { Text = "  3:Metrics  ", X = Pos.Right(btnEvents) + 1, Y = 0, CanFocus = false, ShadowStyle = ShadowStyles.None, NoDecorations = true, NoPadding = true };
        var btnEgress = new Button { Text = "  4:Egress & Drivers  ", X = Pos.Right(btnMetrics) + 1, Y = 0, CanFocus = false, ShadowStyle = ShadowStyles.None, NoDecorations = true, NoPadding = true };
        var btnControl = new Button { Text = "  5:Control RPC  ", X = Pos.Right(btnEgress) + 1, Y = 0, CanFocus = false, ShadowStyle = ShadowStyles.None, NoDecorations = true, NoPadding = true };

        _tabButtons = [btnTopology, btnEvents, btnMetrics, btnEgress, btnControl];

        btnTopology.Accepting += (s, e) => SwitchTab(CockpitTabType.Topology);
        btnEvents.Accepting += (s, e) => SwitchTab(CockpitTabType.Events);
        btnMetrics.Accepting += (s, e) => SwitchTab(CockpitTabType.Metrics);
        btnEgress.Accepting += (s, e) => SwitchTab(CockpitTabType.EgressAndDrivers);
        btnControl.Accepting += (s, e) => SwitchTab(CockpitTabType.ControlRpc);

        _tabBarContainer.Add(btnTopology, btnEvents, btnMetrics, btnEgress, btnControl);

        // 2. Status Banner
        _statusBanner = new Label
        {
            Text = "Scope: obs | Prefix: obs | Nodes: 0 | State: [LIVE] | Events: 0 | Drops: 0",
            X = 0,
            Y = 1,
            Width = Dim.Fill(),
            CanFocus = false
        };

        // 3. Workspace Container
        _contentContainer = new View
        {
            X = 0,
            Y = 2,
            Width = Dim.Fill(),
            Height = Dim.Fill() - 1,
            CanFocus = true
        };

        _topologyTab = new TopologyTab(_app, _obsContext, _state);
        _eventsTab = new EventsTab(_app, _obsContext, _state);
        _metricsTab = new MetricsTab(_app, _obsContext, _state);
        _egressTab = new EgressTab(_app, _obsContext, _state);
        _controlTab = new ControlTab(_app, _obsContext, _state);

        _contentContainer.Add(_topologyTab, _eventsTab, _metricsTab, _egressTab, _controlTab);

        // 4. Context-Sensitive Keybind Footer Bar
        _footerBar = new Label
        {
            Text = " [1-5/F1-F5] Workspace │ [Tab] Next Pane │ [j/k/g/G] Scroll │ [Enter] Inspect │ [n] Isolate │ [Space] Pause │ [?] Help │ [q] Quit ",
            X = 0,
            Y = Pos.AnchorEnd(1),
            Width = Dim.Fill(),
            Height = 1,
            CanFocus = false
        };
        _footerBar.SetScheme(CockpitTheme.UnfocusedTableScheme);

        Add(_tabBarContainer, _statusBanner, _contentContainer, _footerBar);

        SwitchTab(CockpitTabType.Topology);
    }

    public void SwitchTab(CockpitTabType tab)
    {
        _state.ActiveTab = tab;

        string[] labels = ["1:Topology", "2:Events", "3:Metrics", "4:Egress & Drivers", "5:Control RPC"];
        for (int i = 0; i < _tabButtons.Length; i++)
        {
            bool active = (int)tab == i;
            _tabButtons[i].Text = active ? $" ● {labels[i]} " : $"   {labels[i]} ";
            _tabButtons[i].SetScheme(active ? CockpitTheme.ActiveTabButtonScheme : CockpitTheme.InactiveTabButtonScheme);
        }

        _topologyTab.Visible = tab == CockpitTabType.Topology;
        _eventsTab.Visible = tab == CockpitTabType.Events;
        _metricsTab.Visible = tab == CockpitTabType.Metrics;
        _egressTab.Visible = tab == CockpitTabType.EgressAndDrivers;
        _controlTab.Visible = tab == CockpitTabType.ControlRpc;

        switch (tab)
        {
            case CockpitTabType.Topology:
                _topologyTab.FocusPrimaryPane();
                _topologyTab.RefreshView();
                break;
            case CockpitTabType.Events:
                _eventsTab.FocusPrimaryPane();
                _eventsTab.RefreshView();
                break;
            case CockpitTabType.Metrics:
                _metricsTab.FocusPrimaryPane();
                _metricsTab.RefreshView();
                break;
            case CockpitTabType.EgressAndDrivers:
                _egressTab.FocusPrimaryPane();
                _egressTab.RefreshView();
                break;
            case CockpitTabType.ControlRpc:
                _controlTab.FocusPrimaryPane();
                _controlTab.RefreshView();
                break;
        }

        UpdateStatusBanner();
    }

    public void CycleCurrentTabPane(bool forward)
    {
        switch (_state.ActiveTab)
        {
            case CockpitTabType.Topology:
                _topologyTab.CyclePane(forward);
                break;
            case CockpitTabType.Events:
                _eventsTab.CyclePane(forward);
                break;
            case CockpitTabType.Metrics:
                _metricsTab.CyclePane(forward);
                break;
            case CockpitTabType.EgressAndDrivers:
                _egressTab.CyclePane(forward);
                break;
            case CockpitTabType.ControlRpc:
                _controlTab.CyclePane(forward);
                break;
        }
    }

    private bool IsTextInputFocused()
    {
        return MostFocused is TextField;
    }

    public void RefreshCurrentTab()
    {
        UpdateStatusBanner();

        switch (_state.ActiveTab)
        {
            case CockpitTabType.Topology:
                _topologyTab.RefreshView();
                break;
            case CockpitTabType.Events:
                _eventsTab.RefreshView();
                break;
            case CockpitTabType.Metrics:
                _metricsTab.RefreshView();
                break;
            case CockpitTabType.EgressAndDrivers:
                _egressTab.RefreshView();
                break;
            case CockpitTabType.ControlRpc:
                _controlTab.RefreshView();
                break;
        }
    }

    private void UpdateStatusBanner()
    {
        string stateStr = _state.IsPaused ? "[FROZEN]" : (_state.IsHistoricalMode ? "[HISTORICAL]" : "[LIVE]");
        _statusBanner.SetScheme(_state.IsPaused
            ? CockpitTheme.BannerFrozenScheme
            : (_state.IsHistoricalMode ? CockpitTheme.BannerHistoricalScheme : CockpitTheme.BannerLiveScheme));

        int activeCount;
        lock (_state.Lock)
        {
            activeCount = _state.DiscoveredNodes.Count(n => n.State == "ACTIVE");
        }

        string isolatedStr = _state.IsolatedNodeId.HasValue
            ? $" | ISOLATED: N{_state.IsolatedNodeId.Value:D2}"
            : $" | Selected: N{_state.SelectedNodeId:D2}";

        _statusBanner.Text =
            $" Scope: {_obsContext.Config.AppScope} | Prefix: {_obsContext.Config.SegmentPrefix} | " +
            $"Nodes: {activeCount} Active | Stream: {stateStr} | Events: {_state.TotalEventsCount:N0} | Drops: {_state.TotalDroppedFrames:N0}{isolatedStr} ";

        _footerBar.Text = _state.ActiveTab switch
        {
            CockpitTabType.Topology =>
                " [1-5] Workspace │ [Tab] Next Pane │ [j/k/g/G] Scroll │ [Enter] Inspect Node │ [n] Isolate Node │ [m] Gate RPC │ [Space] Pause │ [?] Help │ [q] Quit ",
            CockpitTabType.Events =>
                " [1-5] Workspace │ [Tab] Pane │ [j/k/g/G] Scroll │ [/] Grep │ [s] Severity │ [f] Filter Modal │ [i] Case │ [v] Invert │ [r] History │ [Enter] Inspect ",
            CockpitTabType.Metrics =>
                " [1-5] Workspace │ [Tab] Next Pane │ [j/k/g/G] Scroll │ [Enter] Filter Schema / Inspect Slot │ [a] Clear Schema Filter │ [n] Isolate │ [?] Help ",
            CockpitTabType.EgressAndDrivers =>
                " [1-5] Workspace │ [Tab] Next Pane │ [j/k/g/G] Scroll │ [Enter] Inspect Driver │ [t] Traffic-Only │ [e] Errors-Only DEVT │ [n] Isolate │ [?] Help ",
            CockpitTabType.ControlRpc =>
                " [1-5] Workspace │ [Tab] Next Pane │ [j/k] Select Node │ [h/l/←/→] Select Level │ [w] Cycle Scope │ [Enter] Apply Gate │ [x] Reset │ [u] Query ",
            _ =>
                " [1-5] Workspace │ [Tab] Next Pane │ [j/k/g/G] Scroll │ [Enter] Inspect │ [Space] Pause │ [?] Help │ [q] Quit "
        };
    }

    private void TogglePause()
    {
        _state.IsPaused = !_state.IsPaused;
        UpdateStatusBanner();
    }

    private void ToggleNodeIsolation()
    {
        ushort target = _state.SelectedNodeId;
        if (target == 0)
        {
            lock (_state.Lock)
            {
                if (_state.DiscoveredNodes.Count > 0)
                {
                    target = _state.DiscoveredNodes[0].NodeId;
                    _state.SelectedNodeId = target;
                }
            }
        }

        if (_state.IsolatedNodeId.HasValue && _state.IsolatedNodeId.Value == target)
        {
            _state.IsolatedNodeId = null;
        }
        else if (target > 0)
        {
            _state.IsolatedNodeId = target;
        }

        RefreshCurrentTab();
    }

    private void OpenFilterModal()
    {
        var dlg = new EventFilterDialog(_state, _obsContext);
        _app.Run(dlg);
        RefreshCurrentTab();
    }

    private void OpenGateModal()
    {
        var dlg = new ControlGateDialog(_obsContext, _state, _state.SelectedNodeId);
        _app.Run(dlg);
        RefreshCurrentTab();
    }

    private void OpenHelpModal()
    {
        var dlg = new HelpCheatsheetDialog();
        _app.Run(dlg);
    }

    public void NextTab()
    {
        int next = ((int)_state.ActiveTab + 1) % 5;
        SwitchTab((CockpitTabType)next);
    }

    public void PreviousTab()
    {
        int prev = ((int)_state.ActiveTab - 1 + 5) % 5;
        SwitchTab((CockpitTabType)prev);
    }

    protected override bool OnKeyDown(Key key)
    {
        if (key == Key.Tab || key == Key.Tab.WithShift)
        {
            CycleCurrentTabPane(forward: !key.IsShift);
            return true;
        }

        if (IsTextInputFocused())
        {
            return base.OnKeyDown(key);
        }

        if (key == Key.D1 || key == Key.F1) { SwitchTab(CockpitTabType.Topology); return true; }
        if (key == Key.D2 || key == Key.F2) { SwitchTab(CockpitTabType.Events); return true; }
        if (key == Key.D3 || key == Key.F3) { SwitchTab(CockpitTabType.Metrics); return true; }
        if (key == Key.D4 || key == Key.F4) { SwitchTab(CockpitTabType.EgressAndDrivers); return true; }
        if (key == Key.D5 || key == Key.F5) { SwitchTab(CockpitTabType.ControlRpc); return true; }

        if (_state.ActiveTab != CockpitTabType.ControlRpc)
        {
            if (key == Key.H || key == Key.CursorLeft)
            {
                CycleCurrentTabPane(forward: false);
                return true;
            }

            if (key == Key.L || key == Key.CursorRight)
            {
                CycleCurrentTabPane(forward: true);
                return true;
            }
        }

        if (key == Key.Space || key == Key.P) { TogglePause(); return true; }
        if (key == Key.N) { ToggleNodeIsolation(); return true; }
        if (key == Key.F) { OpenFilterModal(); return true; }
        if (key == Key.M || key == Key.G.WithCtrl || key == Key.G) { OpenGateModal(); return true; }
        if (key == (Key)'?') { OpenHelpModal(); return true; }

        if (key == (Key)'[') { PreviousTab(); return true; }
        if (key == (Key)']') { NextTab(); return true; }

        if (key == (Key)'/')
        {
            SwitchTab(CockpitTabType.Events);
            _eventsTab.FocusGrep();
            return true;
        }

        if (key == Key.R || key == Key.H.WithShift)
        {
            _eventsTab.ToggleHistoryMode();
            RefreshCurrentTab();
            return true;
        }

        if (key == Key.C)
        {
            _state.ClearEvents();
            RefreshCurrentTab();
            return true;
        }

        if (key == Key.Q)
        {
            _app.RequestStop();
            return true;
        }

        return base.OnKeyDown(key);
    }
}
