using System.Data;
using Observability.Cli.Commands.Common;
using Observability.Cli.Configuration;
using Observability.Cli.Tui.State;
using Observability.Control.Client;
using Observability.Core;
using Observability.Core.Control;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Observability.Cli.Tui.Tabs;

public sealed class ControlTab : View
{
    private static readonly DiagnosticLevel[] OrderedLevels =
    [
        DiagnosticLevel.Trace,
        DiagnosticLevel.Debug,
        DiagnosticLevel.Info,
        DiagnosticLevel.Warning,
        DiagnosticLevel.Error,
        DiagnosticLevel.Critical,
        DiagnosticLevel.Off
    ];

    private static readonly string[] LevelLabels =
    [
        "Trace",
        "Debug",
        "Info",
        "Warn",
        "Error",
        "Crit",
        "Off"
    ];

    private readonly IApplication _app;
    private readonly ObservabilityContext _obsContext;
    private readonly CockpitTuiState _state;

    private readonly FrameView _nodesFrame;
    private readonly FrameView _formFrame;
    private readonly FrameView _auditFrame;

    private readonly CockpitTableView _nodesControlTable;
    private readonly ControlDeckView _controlDeck;
    private readonly Label _targetSummaryLabel;
    private readonly Button[] _levelPills;
    private readonly Button _scopeBtn;
    private readonly Button _setBtn;
    private readonly Button _clearBtn;
    private readonly Button _refreshBtn;
    private readonly Label _statusLabel;
    private readonly CockpitTableView _auditTable;

    private ushort _selectedNodeId = 1;
    private byte _selectedHighwayId; // 0 = Global Node Gate, >0 = Specific Highway
    private DiagnosticLevel _selectedLevel = DiagnosticLevel.Info;

    public DiagnosticLevel SelectedLevel
    {
        get => _selectedLevel;
        set
        {
            _selectedLevel = value;
            UpdateDeckVisuals();
        }
    }

    public ushort TargetNodeId => _selectedNodeId;
    public byte TargetHighwayId => _selectedHighwayId;

    public ControlTab(IApplication app, ObservabilityContext obsContext, CockpitTuiState state)
    {
        _app = app;
        _obsContext = obsContext;
        _state = state;

        Width = Dim.Fill();
        Height = Dim.Fill();
        CanFocus = true;

        // 1. Pane A: Cluster Node Control Planes Table
        _nodesFrame = new FrameView
        {
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Percent(34),
            CanFocus = true
        };
        _nodesControlTable = new CockpitTableView();
        _nodesControlTable.ConfigureColumns(
            (5, null),  // NODE
            (7, args => CockpitTheme.GetStatusCellScheme(args.CellValue?.ToString())), // STATUS
            (14, args => CockpitTheme.GetSeverityCellScheme(args.CellValue?.ToString())), // ACTIVE LEVEL
            (10, null), // OVERRIDES
            (14, null), // LAST RPC ACK
            (0, null)   // SOCKET PATH
        );
        _nodesControlTable.HasFocusChanged += (s, e) => UpdateFrameStyles();
        _nodesControlTable.ValueChanged += (s, e) => SyncSelectedNodeFromTable();
        _nodesControlTable.Accepting += (s, e) =>
        {
            SyncSelectedNodeFromTable();
            var dlg = new Modals.ControlGateDialog(_obsContext, _state, _selectedNodeId);
            _app.Run(dlg);
            RefreshView();
        };
        _nodesFrame.Add(_nodesControlTable);

        // 2. Pane B: Interactive Gate Control Deck (Zero string input boxes)
        _formFrame = new FrameView
        {
            X = 0,
            Y = Pos.Bottom(_nodesFrame),
            Width = Dim.Fill(),
            Height = 6,
            CanFocus = true
        };

        _controlDeck = new ControlDeckView(this)
        {
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill()
        };
        _controlDeck.HasFocusChanged += (s, e) => UpdateFrameStyles();

        _targetSummaryLabel = new Label
        {
            Text = "Target Node: [ ● N01 ]   Scope:",
            X = 1,
            Y = 0,
            CanFocus = false
        };

        _scopeBtn = new Button
        {
            Text = " ● Global Node Gate (0x10) [w: cycle] ",
            X = 33,
            Y = 0,
            CanFocus = false,
            ShadowStyle = ShadowStyles.None,
            NoDecorations = true,
            NoPadding = true
        };
        _scopeBtn.Accepting += (s, e) => CycleTargetScope();

        var sevHeader = new Label
        {
            Text = "Severity ([h/l] or [←/→]):",
            X = 1,
            Y = 1,
            CanFocus = false
        };

        _levelPills = new Button[OrderedLevels.Length];
        View prevPill = sevHeader;
        for (int i = 0; i < OrderedLevels.Length; i++)
        {
            var lvl = OrderedLevels[i];
            var pill = new Button
            {
                Text = $"  {LevelLabels[i]}  ",
                X = i == 0 ? 28 : Pos.Right(prevPill) + 1,
                Y = 1,
                CanFocus = false,
                ShadowStyle = ShadowStyles.None,
                NoDecorations = true,
                NoPadding = true
            };
            pill.Accepting += (s, e) =>
            {
                _selectedLevel = lvl;
                UpdateDeckVisuals();
            };
            _levelPills[i] = pill;
            prevPill = pill;
        }

        _setBtn = new Button
        {
            Text = " [Enter] Apply Gate Level ",
            X = 1,
            Y = 2,
            CanFocus = false,
            ShadowStyle = ShadowStyles.None,
            NoDecorations = true,
            NoPadding = true
        };
        _clearBtn = new Button
        {
            Text = " [x] Reset Overrides (0x12) ",
            X = Pos.Right(_setBtn) + 2,
            Y = 2,
            CanFocus = false,
            ShadowStyle = ShadowStyles.None,
            NoDecorations = true,
            NoPadding = true
        };
        _refreshBtn = new Button
        {
            Text = " [u] Query Live State (0x13) ",
            X = Pos.Right(_clearBtn) + 2,
            Y = 2,
            CanFocus = false,
            ShadowStyle = ShadowStyles.None,
            NoDecorations = true,
            NoPadding = true
        };

        _setBtn.Accepting += async (s, e) => await OnSetLevelAsync();
        _clearBtn.Accepting += async (s, e) => await OnClearOverridesAsync();
        _refreshBtn.Accepting += async (s, e) => await OnQueryStateAsync();

        _statusLabel = new Label
        {
            Text = "Status: Ready — Use [h/l] or [←/→] to pick severity, [w] to cycle scope, [Enter] to dispatch.",
            X = 1,
            Y = 3,
            Width = Dim.Fill() - 2,
            CanFocus = false
        };

        _controlDeck.Add(_targetSummaryLabel, _scopeBtn, sevHeader);
        foreach (var pill in _levelPills)
        {
            _controlDeck.Add(pill);
        }
        _controlDeck.Add(_setBtn, _clearBtn, _refreshBtn, _statusLabel);
        _formFrame.Add(_controlDeck);

        // 3. Pane C: Control Wire Frame Audit Log
        _auditFrame = new FrameView
        {
            X = 0,
            Y = Pos.Bottom(_formFrame),
            Width = Dim.Fill(),
            Height = Dim.Fill(),
            CanFocus = true
        };
        _auditTable = new CockpitTableView();
        _auditTable.ConfigureColumns(
            (23, null), // TIMESTAMP (UTC)
            (5, null),  // NODE
            (22, null), // OPERATION
            (8, args => CockpitTheme.GetStatusCellScheme(args.CellValue?.ToString())), // STATUS
            (12, args => CockpitTheme.GetSeverityCellScheme(args.CellValue?.ToString())), // ACTIVE LEVEL
            (10, null), // OVERRIDES
            (0, null)   // DETAILS
        );
        _auditTable.HasFocusChanged += (s, e) => UpdateFrameStyles();
        _auditFrame.Add(_auditTable);

        Add(_nodesFrame, _formFrame, _auditFrame);

        UpdateDeckVisuals();
        UpdateFrameStyles();
        RefreshView();
    }

    private void SyncSelectedNodeFromTable()
    {
        lock (_state.Lock)
        {
            if (_state.DiscoveredNodes.Count > 0)
            {
                int row = Math.Clamp(_nodesControlTable.SelectedRow, 0, _state.DiscoveredNodes.Count - 1);
                _selectedNodeId = _state.DiscoveredNodes[row].NodeId;
                _state.SelectedNodeId = _selectedNodeId;
            }
        }
        UpdateDeckVisuals();
    }

    public void CycleSeverity(int delta)
    {
        int idx = Array.IndexOf(OrderedLevels, _selectedLevel);
        if (idx < 0) idx = 2; // Info
        int nextIdx = (idx + delta + OrderedLevels.Length) % OrderedLevels.Length;
        _selectedLevel = OrderedLevels[nextIdx];
        UpdateDeckVisuals();
    }

    public void CycleTargetScope()
    {
        List<byte> scopes = [0];
        lock (_state.Lock)
        {
            foreach (var h in _state.ActiveHighways)
            {
                byte candidate = (byte)(h.HighwayId + 1);
                if (!scopes.Contains(candidate))
                {
                    scopes.Add(candidate);
                }
            }
        }
        if (scopes.Count == 1)
        {
            scopes.AddRange([1, 2, 3, 4]);
        }

        int curIdx = scopes.IndexOf(_selectedHighwayId);
        int nextIdx = (curIdx + 1) % scopes.Count;
        _selectedHighwayId = scopes[nextIdx];
        UpdateDeckVisuals();
    }

    public void CycleTargetNode(int delta)
    {
        lock (_state.Lock)
        {
            if (_state.DiscoveredNodes.Count == 0) return;
            int idx = _state.DiscoveredNodes.FindIndex(n => n.NodeId == _selectedNodeId);
            if (idx < 0) idx = 0;
            int nextIdx = (idx + delta + _state.DiscoveredNodes.Count) % _state.DiscoveredNodes.Count;
            _selectedNodeId = _state.DiscoveredNodes[nextIdx].NodeId;
            _state.SelectedNodeId = _selectedNodeId;
            TuiNavigationHelper.MoveSelectionAndScroll(_nodesControlTable, 0, nextIdx);
        }
        UpdateDeckVisuals();
    }

    private void UpdateDeckVisuals()
    {
        _targetSummaryLabel.Text = $"Target Node: [ ● N{_selectedNodeId:D2} ]   Scope:";
        _scopeBtn.Text = _selectedHighwayId == 0
            ? " ● Global Node Gate (0x10) [w: cycle] "
            : $" ● Highway Gate H{_selectedHighwayId:D2} (0x11) [w: cycle] ";
        _scopeBtn.SetScheme(_selectedHighwayId == 0 ? CockpitTheme.InactiveTabButtonScheme : CockpitTheme.ActiveTabButtonScheme);

        for (int i = 0; i < OrderedLevels.Length; i++)
        {
            bool isSelected = OrderedLevels[i] == _selectedLevel;
            _levelPills[i].Text = isSelected ? $" ● {LevelLabels[i].ToUpperInvariant()} " : $"   {LevelLabels[i]} ";
            _levelPills[i].SetScheme(isSelected ? CockpitTheme.ActiveTabButtonScheme : CockpitTheme.InactiveTabButtonScheme);
        }

        _setBtn.SetScheme(_controlDeck.HasFocus ? CockpitTheme.ActiveTabButtonScheme : CockpitTheme.InactiveTabButtonScheme);
        _clearBtn.SetScheme(CockpitTheme.InactiveTabButtonScheme);
        _refreshBtn.SetScheme(CockpitTheme.InactiveTabButtonScheme);
        _controlDeck.SetNeedsDraw();
    }

    private void UpdateFrameStyles()
    {
        CockpitTheme.ApplyPaneFocusStyle(
            _nodesFrame,
            _nodesControlTable,
            _nodesControlTable.HasFocus,
            "Cluster Node Control Planes (j/k: Select Node, Enter: Gate Modal)",
            paneIndex: 1);

        CockpitTheme.ApplyPaneFocusStyle(
            _formFrame,
            null,
            _controlDeck.HasFocus,
            "Interactive Gate Control Deck (h/l: Level, w: Scope, Enter: Apply, x: Reset, u: Query)",
            paneIndex: 2);

        CockpitTheme.ApplyPaneFocusStyle(
            _auditFrame,
            _auditTable,
            _auditTable.HasFocus,
            "Control Wire Frame Audit Log (16-Byte ACK Dispatch)",
            paneIndex: 3);

        UpdateDeckVisuals();
    }

    public void RefreshView()
    {
        // 1. Nodes Table
        var nDt = new DataTable();
        nDt.Columns.Add("NODE");
        nDt.Columns.Add("STATUS");
        nDt.Columns.Add("ACTIVE LEVEL");
        nDt.Columns.Add("OVERRIDES");
        nDt.Columns.Add("LAST RPC ACK");
        nDt.Columns.Add("SOCKET PATH");

        lock (_state.Lock)
        {
            if (_selectedNodeId == 0 && _state.DiscoveredNodes.Count > 0)
            {
                _selectedNodeId = _state.DiscoveredNodes[0].NodeId;
            }

            foreach (var n in _state.DiscoveredNodes)
            {
                string socket = CliSocketResolver.ResolveClientSocket(n.NodeId, _obsContext.Config.AppScope);
                string activeLevel = "Info (Default)";
                string overrides = "No";
                string lastAck = n.State;

                if (_state.NodeControlStates.TryGetValue(n.NodeId, out var ctrlState))
                {
                    activeLevel = ctrlState.ActiveLevel.ToString();
                    overrides = ctrlState.HasOverrides ? "YES" : "No";
                    lastAck = ctrlState.LastStatus;
                }

                nDt.Rows.Add($"N{n.NodeId:D2}", n.State, activeLevel, overrides, lastAck, socket);
            }
        }
        TuiNavigationHelper.PreserveTableSelection(_nodesControlTable, nDt);

        // 2. Audit Table
        var aDt = new DataTable();
        aDt.Columns.Add("TIMESTAMP (UTC)");
        aDt.Columns.Add("NODE");
        aDt.Columns.Add("OPERATION");
        aDt.Columns.Add("STATUS");
        aDt.Columns.Add("ACTIVE LEVEL");
        aDt.Columns.Add("OVERRIDES");
        aDt.Columns.Add("DETAILS");

        lock (_state.Lock)
        {
            foreach (var a in _state.AuditLog)
            {
                aDt.Rows.Add(
                    a.Timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff"),
                    $"N{a.NodeId:D2}",
                    a.Operation,
                    a.StatusCode >= 0 ? "OK" : $"ERR ({a.StatusCode})",
                    a.ActiveLevel.ToString(),
                    a.HasOverrides ? "YES" : "NO",
                    a.StatusText
                );
            }
        }
        TuiNavigationHelper.PreserveTableSelection(_auditTable, aDt);
        UpdateDeckVisuals();
    }

    public void FocusPrimaryPane()
    {
        _nodesControlTable.SetFocus();
        UpdateFrameStyles();
    }

    public void CyclePane(bool forward)
    {
        View[] focusRing = [_nodesControlTable, _controlDeck, _auditTable];
        int currentIdx = -1;
        for (int i = 0; i < focusRing.Length; i++)
        {
            if (focusRing[i].HasFocus)
            {
                currentIdx = i;
                break;
            }
        }

        if (currentIdx < 0)
        {
            _nodesControlTable.SetFocus();
            return;
        }

        int nextIdx = forward
            ? (currentIdx + 1) % focusRing.Length
            : (currentIdx - 1 + focusRing.Length) % focusRing.Length;

        focusRing[nextIdx].SetFocus();
    }

    protected override bool OnKeyDown(Key key)
    {
        if (key == Key.X)
        {
            _ = OnClearOverridesAsync();
            return true;
        }

        if (key == Key.U)
        {
            _ = OnQueryStateAsync();
            return true;
        }

        if (key == Key.W)
        {
            CycleTargetScope();
            return true;
        }

        if (key == Key.H || key == Key.CursorLeft)
        {
            CycleSeverity(-1);
            return true;
        }

        if (key == Key.L || key == Key.CursorRight)
        {
            CycleSeverity(1);
            return true;
        }

        return base.OnKeyDown(key);
    }

    public async Task OnSetLevelAsync()
    {
        ushort nid = _selectedNodeId > 0 ? _selectedNodeId : (ushort)1;
        byte hwyId = _selectedHighwayId;
        var targetLevel = _selectedLevel;

        if (_obsContext.IsMockMode)
        {
            string mockMsg = $"[MOCK ACK] Node N{nid:D2} level set to {targetLevel} (Status: OK, Overrides: {hwyId > 0})";
            _statusLabel.Text = mockMsg;
            _state.AddAuditRecord(new RpcAuditRecord(
                DateTime.UtcNow,
                nid,
                hwyId > 0 ? $"SetHighway({hwyId}, {targetLevel})" : $"SetGlobalLevel({targetLevel})",
                0,
                mockMsg,
                targetLevel,
                hwyId > 0
            ));
            RefreshView();
            return;
        }

        _statusLabel.Text = "Dispatching SetLevel wire frame...";
        try
        {
            string socket = CliSocketResolver.ResolveClientSocket(nid, _obsContext.Config.AppScope);
            await using var client = DiagnosticControlClient.CreateUds(socket);
            using var cts = new CancellationTokenSource(1500);

            var connectTask = client.ConnectAsync().AsTask();
            if (await Task.WhenAny(connectTask, Task.Delay(1500, cts.Token)) != connectTask)
            {
                throw new TimeoutException($"Connection timed out attempting to reach control socket '{socket}'");
            }
            await connectTask;

            DiagnosticAckWireFrame ack = hwyId > 0
                ? await client.SetHighwayLevelAsync(hwyId, (byte)targetLevel, targetNodeId: nid)
                : await client.SetGlobalLevelAsync((byte)targetLevel, targetNodeId: nid);

            bool ok = ack.StatusCode >= 0;
            string msg = ok
                ? $"Success: Node {nid} level set to {targetLevel} (ActiveLevel: {((DiagnosticLevel)ack.ActiveLevel)}, Overrides: {ack.HasOverrides != 0})"
                : $"RPC Error ({ack.StatusCode}): {ack.StatusCode}";
            _statusLabel.Text = msg;

            _state.AddAuditRecord(new RpcAuditRecord(
                DateTime.UtcNow,
                nid,
                hwyId > 0 ? $"SetHighway({hwyId}, {targetLevel})" : $"SetGlobalLevel({targetLevel})",
                ack.StatusCode,
                msg,
                (DiagnosticLevel)ack.ActiveLevel,
                ack.HasOverrides != 0
            ));

            RefreshView();
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"Connection Error: {ex.Message}";
        }
    }

    public async Task OnClearOverridesAsync()
    {
        ushort nid = _selectedNodeId > 0 ? _selectedNodeId : (ushort)1;
        byte hwyId = _selectedHighwayId;

        if (_obsContext.IsMockMode)
        {
            string mockMsg = $"[MOCK ACK] Node N{nid:D2} overrides cleared (Status: OK)";
            _statusLabel.Text = mockMsg;
            _state.AddAuditRecord(new RpcAuditRecord(
                DateTime.UtcNow,
                nid,
                $"ClearOverrides(Hwy={hwyId})",
                0,
                mockMsg,
                DiagnosticLevel.Info,
                false
            ));
            RefreshView();
            return;
        }

        _statusLabel.Text = "Dispatching ClearOverrides wire frame...";
        try
        {
            string socket = CliSocketResolver.ResolveClientSocket(nid, _obsContext.Config.AppScope);
            await using var client = DiagnosticControlClient.CreateUds(socket);
            using var cts = new CancellationTokenSource(1500);

            var connectTask = client.ConnectAsync().AsTask();
            if (await Task.WhenAny(connectTask, Task.Delay(1500, cts.Token)) != connectTask)
            {
                throw new TimeoutException($"Connection timed out attempting to reach control socket '{socket}'");
            }
            await connectTask;

            var ack = await client.ResetOverridesAsync(hwyId, targetNodeId: nid);
            bool ok = ack.StatusCode >= 0;
            string msg = ok
                ? $"Success: Node {nid} overrides cleared (ActiveLevel: {((DiagnosticLevel)ack.ActiveLevel)})"
                : $"RPC Error ({ack.StatusCode})";
            _statusLabel.Text = msg;

            _state.AddAuditRecord(new RpcAuditRecord(
                DateTime.UtcNow,
                nid,
                $"ClearOverrides(Hwy={hwyId})",
                ack.StatusCode,
                msg,
                (DiagnosticLevel)ack.ActiveLevel,
                ack.HasOverrides != 0
            ));

            RefreshView();
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"Connection Error: {ex.Message}";
        }
    }

    public async Task OnQueryStateAsync()
    {
        ushort nid = _selectedNodeId > 0 ? _selectedNodeId : (ushort)1;

        if (_obsContext.IsMockMode)
        {
            var currentLevel = _state.NodeControlStates.TryGetValue(nid, out var st) ? st.ActiveLevel : DiagnosticLevel.Info;
            bool hasOvr = _state.NodeControlStates.TryGetValue(nid, out var st2) && st2.HasOverrides;
            string mockMsg = $"[MOCK ACK] Node N{nid:D2} state query: ActiveLevel={currentLevel}, HasOverrides={hasOvr}";
            _statusLabel.Text = mockMsg;
            _state.AddAuditRecord(new RpcAuditRecord(
                DateTime.UtcNow,
                nid,
                "QueryState(0x13)",
                0,
                mockMsg,
                currentLevel,
                hasOvr
            ));
            RefreshView();
            return;
        }

        _statusLabel.Text = "Dispatching QueryState wire frame...";
        try
        {
            string socket = CliSocketResolver.ResolveClientSocket(nid, _obsContext.Config.AppScope);
            await using var client = DiagnosticControlClient.CreateUds(socket);
            using var cts = new CancellationTokenSource(1500);

            var connectTask = client.ConnectAsync().AsTask();
            if (await Task.WhenAny(connectTask, Task.Delay(1500, cts.Token)) != connectTask)
            {
                throw new TimeoutException($"Connection timed out attempting to reach control socket '{socket}'");
            }
            await connectTask;

            var ack = await client.QueryStateAsync(targetNodeId: nid);
            bool ok = ack.StatusCode >= 0;
            string msg = ok
                ? $"Query State Success: RespondingNode={ack.RespondingNodeId}, ActiveLevel={((DiagnosticLevel)ack.ActiveLevel)}, OverridesActive={ack.HasOverrides != 0}"
                : $"Query State Failed ({ack.StatusCode})";
            _statusLabel.Text = msg;

            _state.AddAuditRecord(new RpcAuditRecord(
                DateTime.UtcNow,
                nid,
                "QueryState(0x13)",
                ack.StatusCode,
                msg,
                (DiagnosticLevel)ack.ActiveLevel,
                ack.HasOverrides != 0
            ));

            RefreshView();
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"Connection Error: {ex.Message}";
        }
    }

    public sealed class ControlDeckView : View
    {
        private readonly ControlTab _parent;

        public ControlDeckView(ControlTab parent)
        {
            _parent = parent;
            CanFocus = true;
        }

        protected override bool OnKeyDown(Key a)
        {
            if (a == Key.Tab || a == Key.Tab.WithShift || a == Key.Space)
            {
                return false;
            }

            if (a == Key.H || a == Key.CursorLeft)
            {
                _parent.CycleSeverity(-1);
                return true;
            }

            if (a == Key.L || a == Key.CursorRight)
            {
                _parent.CycleSeverity(1);
                return true;
            }

            if (a == Key.J || a == Key.CursorDown)
            {
                _parent.CycleTargetNode(1);
                return true;
            }

            if (a == Key.K || a == Key.CursorUp)
            {
                _parent.CycleTargetNode(-1);
                return true;
            }

            if (a == Key.W)
            {
                _parent.CycleTargetScope();
                return true;
            }

            if (a == Key.Enter)
            {
                _ = _parent.OnSetLevelAsync();
                return true;
            }

            if (a == Key.X)
            {
                _ = _parent.OnClearOverridesAsync();
                return true;
            }

            if (a == Key.U)
            {
                _ = _parent.OnQueryStateAsync();
                return true;
            }

            return base.OnKeyDown(a);
        }
    }
}
