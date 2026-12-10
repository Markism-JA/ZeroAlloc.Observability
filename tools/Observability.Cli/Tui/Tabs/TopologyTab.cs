using System.Data;
using Observability.Cli.Commands.Common;
using Observability.Cli.Tui.Modals;
using Observability.Cli.Tui.State;
using Observability.Reader.Client;
using Terminal.Gui.App;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Observability.Cli.Tui.Tabs;

public sealed class TopologyTab : View
{
    private readonly IApplication _app;
    private readonly ObservabilityContext _obsContext;
    private readonly CockpitTuiState _state;

    private readonly FrameView _nodesFrame;
    private readonly CockpitTableView _nodesTable;

    private readonly FrameView _transitionsFrame;
    private readonly CockpitTableView _transitionsTable;

    private readonly FrameView _sbFrame;
    private readonly Label _superblockLabel;

    private readonly FrameView _partitionsFrame;
    private readonly CockpitTableView _partitionsTable;

    private readonly FrameView _highwaysFrame;
    private readonly CockpitTableView _highwaysTable;

    public TopologyTab(IApplication app, ObservabilityContext obsContext, CockpitTuiState state)
    {
        _app = app;
        _obsContext = obsContext;
        _state = state;

        CanFocus = true;
        Width = Dim.Fill();
        Height = Dim.Fill();

        // 1. Left Container: Nodes + Topology Transitions
        var leftContainer = new View
        {
            CanFocus = true,
            X = 0,
            Y = 0,
            Width = Dim.Percent(46),
            Height = Dim.Fill()
        };

        _nodesFrame = new FrameView
        {
            CanFocus = true,
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Percent(62)
        };

        _nodesTable = new CockpitTableView
        {
            Width = Dim.Fill(),
            Height = Dim.Fill()
        };
        _nodesTable.ConfigureColumns(
            (5, null), // NODE
            (7, args => CockpitTheme.GetStatusCellScheme(args.CellValue?.ToString())), // STATUS
            (9, null), // HEARTBEAT
            (4, null), // DAEM
            (4, null), // DEVT
            (4, null), // DRVM
            (4, null), // METR
            (4, null), // EVNT
            (0, null)  // RINGS
        );
        _nodesTable.ValueChanged += (s, e) => OnNodeSelectionChanged();
        _nodesTable.Accepting += (s, e) => OpenNodeModal();
        _nodesTable.HasFocusChanged += (s, e) =>
            CockpitTheme.ApplyPaneFocusStyle(_nodesFrame, _nodesTable, _nodesTable.HasFocus, "Discovered Nodes (Enter:Inspect n:Isolate)", 1);
        _nodesFrame.Add(_nodesTable);

        _transitionsFrame = new FrameView
        {
            CanFocus = true,
            X = 0,
            Y = Pos.Bottom(_nodesFrame),
            Width = Dim.Fill(),
            Height = Dim.Fill()
        };

        _transitionsTable = new CockpitTableView
        {
            Width = Dim.Fill(),
            Height = Dim.Fill()
        };
        _transitionsTable.ConfigureColumns(
            (13, null), // TIME (UTC)
            (5, null),  // NODE
            (0, args => CockpitTheme.GetStatusCellScheme(args.CellValue?.ToString())) // TRANSITION
        );
        _transitionsTable.HasFocusChanged += (s, e) =>
            CockpitTheme.ApplyPaneFocusStyle(_transitionsFrame, _transitionsTable, _transitionsTable.HasFocus, "Topology Transitions (PollTopology)", 2);
        _transitionsFrame.Add(_transitionsTable);

        leftContainer.Add(_nodesFrame, _transitionsFrame);

        // 2. Right Container: Superblock + Partitions + Highways
        var rightContainer = new View
        {
            CanFocus = true,
            X = Pos.Right(leftContainer),
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill()
        };

        _sbFrame = new FrameView
        {
            CanFocus = false,
            Title = "  Selected Node Superblock (OBS1 Header)  ",
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = 5
        };
        _sbFrame.SetScheme(CockpitTheme.UnfocusedPaneScheme);

        _superblockLabel = new Label
        {
            CanFocus = false,
            X = 1,
            Y = 0,
            Width = Dim.Fill() - 1,
            Height = Dim.Fill()
        };
        _sbFrame.Add(_superblockLabel);

        _partitionsFrame = new FrameView
        {
            CanFocus = true,
            X = 0,
            Y = Pos.Bottom(_sbFrame),
            Width = Dim.Fill(),
            Height = Dim.Percent(48)
        };
        _partitionsTable = new CockpitTableView
        {
            Width = Dim.Fill(),
            Height = Dim.Fill()
        };
        _partitionsTable.ConfigureColumns(
            (6, null),  // TAG
            (11, null), // OFFSET
            (10, null), // LENGTH
            (6, null),  // ALIGN
            (0, null)   // CAPACITY
        );
        _partitionsTable.HasFocusChanged += (s, e) =>
            CockpitTheme.ApplyPaneFocusStyle(_partitionsFrame, _partitionsTable, _partitionsTable.HasFocus, "Memory Partitions Layout (/dev/shm)", 3);
        _partitionsFrame.Add(_partitionsTable);

        _highwaysFrame = new FrameView
        {
            CanFocus = true,
            X = 0,
            Y = Pos.Bottom(_partitionsFrame),
            Width = Dim.Fill(),
            Height = Dim.Fill()
        };
        _highwaysTable = new CockpitTableView
        {
            Width = Dim.Fill(),
            Height = Dim.Fill()
        };
        _highwaysTable.ConfigureColumns(
            (5, null),  // HWY
            (8, args => CockpitTheme.GetStatusCellScheme(args.CellValue?.ToString())), // HEALTH
            (20, null), // SENDER
            (6, null),  // TID
            (0, null)   // OVERRUNS
        );
        _highwaysTable.HasFocusChanged += (s, e) =>
            CockpitTheme.ApplyPaneFocusStyle(_highwaysFrame, _highwaysTable, _highwaysTable.HasFocus, "Active Execution Highways (Ring Buffers)", 4);
        _highwaysFrame.Add(_highwaysTable);

        rightContainer.Add(_sbFrame, _partitionsFrame, _highwaysFrame);

        Add(leftContainer, rightContainer);

        CockpitTheme.ApplyPaneFocusStyle(_nodesFrame, _nodesTable, true, "Discovered Nodes (Enter:Inspect n:Isolate)", 1);
        CockpitTheme.ApplyPaneFocusStyle(_transitionsFrame, _transitionsTable, false, "Topology Transitions (PollTopology)", 2);
        CockpitTheme.ApplyPaneFocusStyle(_partitionsFrame, _partitionsTable, false, "Memory Partitions Layout (/dev/shm)", 3);
        CockpitTheme.ApplyPaneFocusStyle(_highwaysFrame, _highwaysTable, false, "Active Execution Highways (Ring Buffers)", 4);

        RefreshView();
    }

    public void RefreshView()
    {
        // 1. Update Nodes Table
        var dt = new DataTable();
        dt.Columns.Add("NODE");
        dt.Columns.Add("STATUS");
        dt.Columns.Add("HEARTBEAT");
        dt.Columns.Add("DAEM");
        dt.Columns.Add("DEVT");
        dt.Columns.Add("DRVM");
        dt.Columns.Add("METR");
        dt.Columns.Add("EVNT");
        dt.Columns.Add("RINGS");

        lock (_state.Lock)
        {
            foreach (var n in _state.DiscoveredNodes)
            {
                bool isIso = _state.IsolatedNodeId.HasValue && _state.IsolatedNodeId.Value == n.NodeId;
                string nodeStr = isIso ? $"*N{n.NodeId:D2}" : $"N{n.NodeId:D2}";
                dt.Rows.Add(
                    nodeStr,
                    n.State,
                    n.Heartbeat,
                    n.HasDaem ? "✓" : "·",
                    n.HasDevt ? "✓" : "·",
                    n.HasDrvm ? "✓" : "·",
                    n.HasMetr ? "✓" : "·",
                    n.HasEvnt ? "✓" : "·",
                    n.ActiveRings.ToString()
                );
            }
        }

        TuiNavigationHelper.PreserveTableSelection(_nodesTable, dt);

        // 2. Update Topology Transitions Table
        var tDt = new DataTable();
        tDt.Columns.Add("TIME (UTC)");
        tDt.Columns.Add("NODE");
        tDt.Columns.Add("TRANSITION");

        lock (_state.Lock)
        {
            foreach (var tr in _state.TopologyTransitions)
            {
                tDt.Rows.Add(
                    tr.Timestamp.ToString("HH:mm:ss.fff"),
                    $"N{tr.NodeId:D2}",
                    tr.TransitionType.ToString().ToUpperInvariant()
                );
            }
        }
        TuiNavigationHelper.PreserveTableSelection(_transitionsTable, tDt);

        OnNodeSelectionChanged();
    }

    private void OnNodeSelectionChanged()
    {
        ushort targetNodeId = 0;
        lock (_state.Lock)
        {
            if (_state.DiscoveredNodes.Count > 0)
            {
                int row = Math.Clamp(_nodesTable.Value?.SelectedCell.Y ?? 0, 0, _state.DiscoveredNodes.Count - 1);
                targetNodeId = _state.DiscoveredNodes[row].NodeId;
                _state.SelectedNodeId = targetNodeId;
            }
        }

        // Update Superblock & Partitions (Live SHM or Mock fallback)
        NodeInspectionReport report = default;
        bool hasReport = _obsContext.Session != null && _obsContext.Session.TryInspectNode(targetNodeId, out report);
        if (!hasReport && _obsContext.IsMockMode && CockpitMockDataProvider.TryGetMockInspectionReport(targetNodeId, out var mockReport))
        {
            report = mockReport;
            hasReport = true;
        }

        if (hasReport)
        {
            string isoTag = (_state.IsolatedNodeId.HasValue && _state.IsolatedNodeId.Value == report.NodeId)
                ? " [ISOLATED]"
                : "";
            _superblockLabel.Text =
                $"Node ID:     N{report.NodeId:D2}{isoTag}  |  Magic: 0x{report.Magic:X8} ({(report.Magic == 0x4F425331 ? "OBS1" : "Invalid")})\n" +
                $"ABI Version: {report.AbiVersion}  |  Size: {report.TotalByteLength:N0} bytes ({report.TotalByteLength / (1024.0 * 1024.0):F2} MB)\n" +
                $"Status:      {(report.IsActive ? "ACTIVE" : "STALE")}  |  Active Rings: {report.ActiveRings}";

            var pDt = new DataTable();
            pDt.Columns.Add("TAG");
            pDt.Columns.Add("OFFSET");
            pDt.Columns.Add("LENGTH");
            pDt.Columns.Add("ALIGN");
            pDt.Columns.Add("CAPACITY");

            foreach (var p in report.Partitions)
            {
                pDt.Rows.Add(p.Tag, $"0x{(ulong)p.Offset:X8}", $"{p.Length:N0}", p.Alignment.ToString(), $"{p.Capacity:N0}");
            }
            TuiNavigationHelper.PreserveTableSelection(_partitionsTable, pDt);
        }
        else
        {
            _superblockLabel.Text = $"Node N{targetNodeId:D2} not currently mapped in shared memory.";
            var emptyDt = new DataTable();
            emptyDt.Columns.Add("TAG");
            emptyDt.Columns.Add("OFFSET");
            emptyDt.Columns.Add("LENGTH");
            emptyDt.Columns.Add("ALIGN");
            emptyDt.Columns.Add("CAPACITY");
            TuiNavigationHelper.PreserveTableSelection(_partitionsTable, emptyDt);
        }

        // Update Highways Table
        var hDt = new DataTable();
        hDt.Columns.Add("HWY");
        hDt.Columns.Add("HEALTH");
        hDt.Columns.Add("SENDER");
        hDt.Columns.Add("TID");
        hDt.Columns.Add("OVERRUNS");

        lock (_state.Lock)
        {
            foreach (var h in _state.ActiveHighways)
            {
                hDt.Rows.Add($"H{h.HighwayId:D2}", h.Health, h.SenderName, h.ThreadId.ToString(), h.Overruns.ToString("N0"));
            }
        }
        TuiNavigationHelper.PreserveTableSelection(_highwaysTable, hDt);
    }

    private void OpenNodeModal()
    {
        ushort nid = _state.SelectedNodeId;
        var dlg = new NodeDetailDialog(_obsContext, nid, _state);
        _app.Run(dlg);
        RefreshView();
    }

    public void FocusPrimaryPane()
    {
        _nodesTable.SetFocus();
    }

    public void CyclePane(bool forward)
    {
        View[] panes = [_nodesTable, _transitionsTable, _partitionsTable, _highwaysTable];
        int currentIdx = -1;
        for (int i = 0; i < panes.Length; i++)
        {
            if (panes[i].HasFocus)
            {
                currentIdx = i;
                break;
            }
        }

        if (currentIdx < 0)
        {
            _nodesTable.SetFocus();
            return;
        }

        int nextIdx = forward
            ? (currentIdx + 1) % panes.Length
            : (currentIdx - 1 + panes.Length) % panes.Length;

        panes[nextIdx].SetFocus();
    }
}
