using Observability.Cli.Commands.Common;
using Observability.Cli.Configuration;
using Observability.Cli.Tui.State;
using Observability.Control.Client;
using Observability.Core;
using Observability.Core.Control;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Observability.Cli.Tui.Modals;

public sealed class ControlGateDialog : Dialog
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
        "1:Trace",
        "2:Debug",
        "3:Info",
        "4:Warn",
        "5:Error",
        "6:Crit",
        "0:Off"
    ];

    private readonly ObservabilityContext _obsContext;
    private readonly CockpitTuiState _state;
    private readonly Label _targetSummaryLabel;
    private readonly Button[] _levelPills;
    private readonly Label _statusLabel;

    private ushort _targetNodeId;
    private byte _targetHighwayId;
    private DiagnosticLevel _currentSelectedLevel = DiagnosticLevel.Info;

    public ControlGateDialog(ObservabilityContext obsContext, CockpitTuiState state, ushort defaultNodeId = 0)
    {
        _obsContext = obsContext;
        _state = state;
        _targetNodeId = defaultNodeId > 0 ? defaultNodeId : (ushort)1;

        Title = "Diagnostic Gate Control Plane (UDS RPC)";
        Width = 76;
        Height = 20;
        SetScheme(CockpitTheme.ModalScheme);

        _targetSummaryLabel = new Label
        {
            Text = $"Target Node: [ ● N{_targetNodeId:D2} ]   │   Scope: [ ● Global Node Gate (0x10) ]",
            X = 2,
            Y = 1,
            Width = Dim.Fill() - 4
        };

        var levelHeader = new Label { Text = "Select Severity ([h/l], [←/→], or [1-6/0]):", X = 2, Y = 3 };

        _levelPills = new Button[OrderedLevels.Length];
        View? prevPill = null;
        for (int i = 0; i < OrderedLevels.Length; i++)
        {
            var lvl = OrderedLevels[i];
            var pill = new Button
            {
                Text = $"  {LevelLabels[i]}  ",
                X = prevPill == null ? 2 : Pos.Right(prevPill) + 1,
                Y = 5,
                CanFocus = false,
                ShadowStyle = ShadowStyles.None,
                NoDecorations = true,
                NoPadding = true
            };
            pill.Accepting += (s, e) => SelectLevel(lvl);
            _levelPills[i] = pill;
            prevPill = pill;
        }

        var quickSelectLabel = new Label
        {
            Text = "KEYBOARD NAVIGATION:\n" +
                   "  [h / l] or [← / →]   Cycle Severity Level (Trace .. Critical / Off)\n" +
                   "  [1..6 / 0]           Direct Severity Level Selection\n" +
                   "  [j / k] or [↑ / ↓]   Cycle Target Node ID\n" +
                   "  [w]                  Cycle Scope (Global Node Gate <-> Highway Gate)\n" +
                   "  [Enter]              Dispatch SetLevel RPC     [c / x] Clear Overrides",
            X = 2,
            Y = 7,
            Width = Dim.Fill() - 2,
            Height = 6
        };

        _statusLabel = new Label
        {
            Text = "Status: Ready",
            X = 2,
            Y = 14,
            Width = Dim.Fill() - 2
        };

        var applyBtn = new Button { Text = " [Enter] Apply Gate Level ", X = 4, Y = 16, ShadowStyle = ShadowStyles.None, NoDecorations = true, NoPadding = true };
        var clearBtn = new Button { Text = " [c/x] Reset Overrides ", X = Pos.Right(applyBtn) + 2, Y = 16, ShadowStyle = ShadowStyles.None, NoDecorations = true, NoPadding = true };
        var closeBtn = new Button { Text = " [Esc] Close ", X = Pos.Right(clearBtn) + 2, Y = 16, ShadowStyle = ShadowStyles.None, NoDecorations = true, NoPadding = true };

        applyBtn.Accepting += async (s, e) => await DispatchSetLevelAsync();
        clearBtn.Accepting += async (s, e) => await DispatchClearOverridesAsync();
        closeBtn.Accepting += (s, e) => RequestStop();

        Add(_targetSummaryLabel, levelHeader);
        foreach (var pill in _levelPills)
        {
            Add(pill);
        }
        Add(quickSelectLabel, _statusLabel, applyBtn, clearBtn, closeBtn);

        UpdateVisuals();
        applyBtn.SetFocus();
    }

    private void SelectLevel(DiagnosticLevel level)
    {
        _currentSelectedLevel = level;
        UpdateVisuals();
        _statusLabel.Text = $"Selected: {_currentSelectedLevel} (press Enter to dispatch)";
    }

    private void CycleSeverity(int delta)
    {
        int idx = Array.IndexOf(OrderedLevels, _currentSelectedLevel);
        if (idx < 0) idx = 2;
        int nextIdx = (idx + delta + OrderedLevels.Length) % OrderedLevels.Length;
        SelectLevel(OrderedLevels[nextIdx]);
    }

    private void CycleNode(int delta)
    {
        lock (_state.Lock)
        {
            if (_state.DiscoveredNodes.Count == 0) return;
            int idx = _state.DiscoveredNodes.FindIndex(n => n.NodeId == _targetNodeId);
            if (idx < 0) idx = 0;
            int nextIdx = (idx + delta + _state.DiscoveredNodes.Count) % _state.DiscoveredNodes.Count;
            _targetNodeId = _state.DiscoveredNodes[nextIdx].NodeId;
        }
        UpdateVisuals();
    }

    private void CycleScope()
    {
        _targetHighwayId = (byte)((_targetHighwayId + 1) % 5);
        UpdateVisuals();
    }

    private void UpdateVisuals()
    {
        string scopeText = _targetHighwayId == 0
            ? "Global Node Gate (0x10)"
            : $"Highway H{_targetHighwayId:D2} Gate (0x11)";
        _targetSummaryLabel.Text = $"Target Node: [ ● N{_targetNodeId:D2} ]   │   Scope: [ ● {scopeText} ]";

        for (int i = 0; i < OrderedLevels.Length; i++)
        {
            bool active = OrderedLevels[i] == _currentSelectedLevel;
            _levelPills[i].Text = active ? $" ● {LevelLabels[i].ToUpperInvariant()} " : $"   {LevelLabels[i]} ";
            _levelPills[i].SetScheme(active ? CockpitTheme.ActiveTabButtonScheme : CockpitTheme.InactiveTabButtonScheme);
        }
    }

    public async Task DispatchSetLevelAsync()
    {
        ushort nid = _targetNodeId;
        byte hwyId = _targetHighwayId;
        _statusLabel.Text = "Sending RPC frame...";

        if (_obsContext.IsMockMode)
        {
            string opName = hwyId > 0 ? $"SetHighway({hwyId}, {_currentSelectedLevel})" : $"SetGlobalLevel({_currentSelectedLevel})";
            string mockMsg = $"[MOCK ACK] Node N{nid:D2} level set to {_currentSelectedLevel} (Status: OK, Overrides: {hwyId > 0})";
            _statusLabel.Text = mockMsg;
            _state.AddAuditRecord(new RpcAuditRecord(
                DateTime.UtcNow,
                nid,
                opName,
                0,
                mockMsg,
                _currentSelectedLevel,
                hwyId > 0
            ));
            return;
        }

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
                ? await client.SetHighwayLevelAsync(hwyId, (byte)_currentSelectedLevel, targetNodeId: nid)
                : await client.SetGlobalLevelAsync((byte)_currentSelectedLevel, targetNodeId: nid);

            bool ok = ack.StatusCode >= 0;
            string resultStr = ok
                ? $"Success: Node {nid} ActiveLevel={((DiagnosticLevel)ack.ActiveLevel)} Overrides={ack.HasOverrides != 0}"
                : $"Failed ({ack.StatusCode}): {ack.StatusCode}";
            _statusLabel.Text = resultStr;

            _state.AddAuditRecord(new RpcAuditRecord(
                DateTime.UtcNow,
                nid,
                hwyId > 0 ? $"SetHighway({hwyId}, {_currentSelectedLevel})" : $"SetGlobalLevel({_currentSelectedLevel})",
                ack.StatusCode,
                resultStr,
                (DiagnosticLevel)ack.ActiveLevel,
                ack.HasOverrides != 0
            ));
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"Connection Error: {ex.Message}";
        }
    }

    public async Task DispatchClearOverridesAsync()
    {
        ushort nid = _targetNodeId;
        byte hwyId = _targetHighwayId;
        _statusLabel.Text = "Clearing overrides...";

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
            return;
        }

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
            string resultStr = ok
                ? $"Success: Node {nid} overrides cleared (ActiveLevel={((DiagnosticLevel)ack.ActiveLevel)})"
                : $"Failed ({ack.StatusCode})";
            _statusLabel.Text = resultStr;

            _state.AddAuditRecord(new RpcAuditRecord(
                DateTime.UtcNow,
                nid,
                $"ClearOverrides(Hwy={hwyId})",
                ack.StatusCode,
                resultStr,
                (DiagnosticLevel)ack.ActiveLevel,
                ack.HasOverrides != 0
            ));
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"Connection Error: {ex.Message}";
        }
    }

    protected override bool OnKeyDown(Key key)
    {
        if (key == Key.Esc || key == Key.Q)
        {
            RequestStop();
            return true;
        }

        if (key == Key.H || key == Key.CursorLeft) { CycleSeverity(-1); return true; }
        if (key == Key.L || key == Key.CursorRight) { CycleSeverity(1); return true; }
        if (key == Key.J || key == Key.CursorDown) { CycleNode(1); return true; }
        if (key == Key.K || key == Key.CursorUp) { CycleNode(-1); return true; }
        if (key == Key.W) { CycleScope(); return true; }

        if (key == Key.D1) { SelectLevel(DiagnosticLevel.Trace); return true; }
        if (key == Key.D2) { SelectLevel(DiagnosticLevel.Debug); return true; }
        if (key == Key.D3) { SelectLevel(DiagnosticLevel.Info); return true; }
        if (key == Key.D4) { SelectLevel(DiagnosticLevel.Warning); return true; }
        if (key == Key.D5) { SelectLevel(DiagnosticLevel.Error); return true; }
        if (key == Key.D6) { SelectLevel(DiagnosticLevel.Critical); return true; }
        if (key == Key.D0) { SelectLevel(DiagnosticLevel.Off); return true; }

        if (key == Key.C || key == Key.X)
        {
            _ = DispatchClearOverridesAsync();
            return true;
        }

        if (key == Key.Enter)
        {
            _ = DispatchSetLevelAsync();
            return true;
        }

        return base.OnKeyDown(key);
    }
}
