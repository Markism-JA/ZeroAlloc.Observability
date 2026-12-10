using System.Data;
using Observability.Cli.Commands.Common;
using Observability.Cli.Tui.State;
using Observability.Core.Egress;
using Observability.Reader.Client;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Observability.Cli.Tui.Modals;

public sealed class NodeDetailDialog : Dialog
{
    private readonly CockpitTuiState? _state;
    private readonly ushort _nodeId;
    private readonly FrameView? _partitionsFrame;
    private readonly FrameView? _highwaysFrame;

    public CockpitTableView? PartitionsTable { get; }
    public CockpitTableView? HighwaysTable { get; }

    public NodeDetailDialog(ObservabilityContext obsContext, ushort nodeId, CockpitTuiState? state = null)
    {
        _state = state;
        _nodeId = nodeId;

        Title = $"Node N{nodeId:D2} — Superblock, Partitions & Highways Inspector";
        Width = Dim.Percent(86);
        Height = Dim.Percent(84);
        SetScheme(CockpitTheme.ModalScheme);

        NodeInspectionReport report = default;
        bool hasReport = obsContext.Session != null && obsContext.Session.TryInspectNode(nodeId, out report);
        if (!hasReport && obsContext.IsMockMode && CockpitMockDataProvider.TryGetMockInspectionReport(nodeId, out var mockReport))
        {
            report = mockReport;
            hasReport = true;
        }

        if (!hasReport)
        {
            var errorLabel = new Label
            {
                Text = $"Node {nodeId} not found or currently unmapped in shared memory.",
                X = Pos.Center(),
                Y = Pos.Center()
            };
            Add(errorLabel);
            var closeErrBtn = new Button
            {
                Text = "Close (Esc)",
                X = Pos.Center(),
                Y = Pos.Bottom(errorLabel) + 1,
                ShadowStyle = ShadowStyles.None
            };
            closeErrBtn.Accepting += (s, e) => RequestStop();
            Add(closeErrBtn);
            return;
        }

        var metaFrame = new FrameView
        {
            Title = "  Superblock Header (OBS1)  ",
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = 6,
            CanFocus = false
        };
        metaFrame.SetScheme(CockpitTheme.UnfocusedPaneScheme);

        string magicStr = report.Magic == 0x4F425331 ? "0x4F425331 (OBS1 - Valid)" : $"0x{report.Magic:X8} (Invalid)";
        string isoStatus = (_state?.IsolatedNodeId == nodeId) ? " [ISOLATED]" : "";
        var metaLabel = new Label
        {
            X = 1,
            Y = 0,
            Width = Dim.Fill() - 1,
            Height = Dim.Fill(),
            CanFocus = false,
            Text = $"Node ID:        N{report.NodeId:D2}{isoStatus}  |  Magic: {magicStr}  |  ABI Version: {report.AbiVersion}\n" +
                   $"Total Size:     {report.TotalByteLength:N0} bytes ({report.TotalByteLength / (1024.0 * 1024.0):F2} MB)\n" +
                   $"Status:         {(report.IsActive ? "ACTIVE" : "STALE / DETACHED")}  |  Active Rings: {report.ActiveRings}\n" +
                   $"Keys:           [j/k/↑/↓] Scroll Rows  │  [Tab] Switch Pane  │  [n] Isolate Node  │  [Esc/q] Close"
        };
        metaFrame.Add(metaLabel);

        _partitionsFrame = new FrameView
        {
            X = 0,
            Y = Pos.Bottom(metaFrame),
            Width = Dim.Fill(),
            Height = Dim.Percent(52),
            CanFocus = true
        };

        PartitionsTable = new CockpitTableView
        {
            Width = Dim.Fill(),
            Height = Dim.Fill()
        };
        PartitionsTable.HasFocusChanged += (s, e) => UpdateFocusStyles();

        var dt = new DataTable();
        dt.Columns.Add("TAG");
        dt.Columns.Add("OFFSET (HEX)");
        dt.Columns.Add("LENGTH (BYTES)");
        dt.Columns.Add("ALIGN");
        dt.Columns.Add("CAPACITY / DETAILS");

        foreach (var p in report.Partitions)
        {
            string details = p.Tag switch
            {
                Segments.DaemonMetricsSegment => $"{p.Capacity} bytes (Seqlock Throughput)",
                Segments.DaemonEventSegment => $"{p.Capacity:N0} slots (Ring Fault Log)",
                Segments.DriverMetricsSegment => $"{p.Capacity:N0} slots (Seqlock Drivers)",
                Segments.MetricSlabSegment => $"{p.Capacity:N0} slots (Double-Buffered)",
                Segments.EventWindowSegment => $"{p.Capacity:N0} slots (Chronological Ring)",
                _ => $"{p.Capacity:N0} slots"
            };

            dt.Rows.Add(
                p.Tag,
                $"0x{(ulong)p.Offset:X8}",
                $"{p.Length:N0}",
                p.Alignment.ToString(),
                details
            );
        }

        PartitionsTable.Table = new DataTableSource(dt);
        _partitionsFrame.Add(PartitionsTable);

        _highwaysFrame = new FrameView
        {
            X = 0,
            Y = Pos.Bottom(_partitionsFrame),
            Width = Dim.Fill(),
            Height = Dim.Fill() - 1,
            CanFocus = true
        };

        HighwaysTable = new CockpitTableView
        {
            Width = Dim.Fill(),
            Height = Dim.Fill()
        };
        HighwaysTable.HasFocusChanged += (s, e) => UpdateFocusStyles();

        var hDt = new DataTable();
        hDt.Columns.Add("HWY");
        hDt.Columns.Add("HEALTH");
        hDt.Columns.Add("SENDER");
        hDt.Columns.Add("TID");
        hDt.Columns.Add("OVERRUNS");

        if (_state != null)
        {
            lock (_state.Lock)
            {
                foreach (var h in _state.ActiveHighways)
                {
                    hDt.Rows.Add($"H{h.HighwayId:D2}", h.Health, h.SenderName, h.ThreadId.ToString(), h.Overruns.ToString("N0"));
                }
            }
        }
        if (hDt.Rows.Count == 0)
        {
            for (uint r = 0; r < Math.Max(1u, report.ActiveRings); r++)
            {
                hDt.Rows.Add($"H{r:D2}", report.IsActive ? "HEALTHY" : "STALE", $"RingWorker_{r}", (1000 + r).ToString(), "0");
            }
        }

        HighwaysTable.Table = new DataTableSource(hDt);
        _highwaysFrame.Add(HighwaysTable);

        var footerHint = new Label
        {
            Text = " [j/k/↑/↓] Navigate Rows │ [Tab] Switch Partitions/Highways │ [n] Isolate Node │ [Esc/q] Close ",
            X = 0,
            Y = Pos.AnchorEnd(1),
            Width = Dim.Fill(),
            Height = 1,
            CanFocus = false
        };
        footerHint.SetScheme(CockpitTheme.UnfocusedTableScheme);

        Add(metaFrame, _partitionsFrame, _highwaysFrame, footerHint);

        PartitionsTable.SetFocus();
        UpdateFocusStyles();
    }

    private void UpdateFocusStyles()
    {
        if (_partitionsFrame != null && PartitionsTable != null)
        {
            CockpitTheme.ApplyPaneFocusStyle(
                _partitionsFrame,
                PartitionsTable,
                PartitionsTable.HasFocus,
                "Memory Partitions Layout (/dev/shm)",
                paneIndex: 1);
        }

        if (_highwaysFrame != null && HighwaysTable != null)
        {
            CockpitTheme.ApplyPaneFocusStyle(
                _highwaysFrame,
                HighwaysTable,
                HighwaysTable.HasFocus,
                "Active Execution Highways (Ring Buffers)",
                paneIndex: 2);
        }
    }

    public void CycleModalPane()
    {
        if (PartitionsTable == null || HighwaysTable == null) return;
        if (PartitionsTable.HasFocus)
        {
            HighwaysTable.SetFocus();
        }
        else
        {
            PartitionsTable.SetFocus();
        }
        UpdateFocusStyles();
    }

    protected override bool OnKeyDown(Key key)
    {
        if (key == Key.Esc || key == Key.Q)
        {
            RequestStop();
            return true;
        }

        if (key == Key.Tab || key == Key.Tab.WithShift || key == Key.H || key == Key.L || key == Key.CursorLeft || key == Key.CursorRight)
        {
            CycleModalPane();
            return true;
        }

        if (key == Key.N && _state != null)
        {
            _state.IsolatedNodeId = _state.IsolatedNodeId == _nodeId ? null : _nodeId;
            RequestStop();
            return true;
        }

        var activeTable = (HighwaysTable != null && HighwaysTable.HasFocus) ? HighwaysTable : PartitionsTable;
        if (activeTable != null && TuiNavigationHelper.HandleVimTableKeys(activeTable, key))
        {
            return true;
        }

        return base.OnKeyDown(key);
    }
}
