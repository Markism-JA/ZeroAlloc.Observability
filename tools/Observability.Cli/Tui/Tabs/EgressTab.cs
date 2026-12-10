using System.Data;
using System.Diagnostics;
using Observability.Cli.Commands.Common;
using Observability.Cli.Formatting;
using Observability.Cli.Tui.Modals;
using Observability.Cli.Tui.State;
using Observability.Core.Egress;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Observability.Cli.Tui.Tabs;

public sealed class EgressTab : View
{
    private readonly IApplication _app;
    private readonly ObservabilityContext _obsContext;
    private readonly CockpitTuiState _state;

    private readonly FrameView _daemonFrame;
    private readonly Label _daemonText;
    private readonly FrameView _driversFrame;
    private readonly CockpitTableView _driversTable;
    private readonly FrameView _devtFrame;
    private readonly CockpitTableView _devtTable;

    private List<DriverSummaryModel> _displayedDrivers = [];

    public EgressTab(IApplication app, ObservabilityContext obsContext, CockpitTuiState state)
    {
        _app = app;
        _obsContext = obsContext;
        _state = state;

        Width = Dim.Fill();
        Height = Dim.Fill();
        CanFocus = true;

        _daemonFrame = new FrameView
        {
            Title = "  Egress Pipeline Daemon Diagnostics (DAEM Seqlock)  ",
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = 6,
            CanFocus = false
        };
        _daemonFrame.SetScheme(CockpitTheme.UnfocusedPaneScheme);
        _daemonText = new Label
        {
            X = 1,
            Y = 0,
            Width = Dim.Fill() - 2,
            Height = Dim.Fill(),
            CanFocus = false
        };
        _daemonFrame.Add(_daemonText);

        _driversFrame = new FrameView
        {
            X = 0,
            Y = Pos.Bottom(_daemonFrame),
            Width = Dim.Fill(),
            Height = Dim.Percent(48),
            CanFocus = true
        };
        _driversTable = new CockpitTableView();
        _driversTable.ConfigureColumns(
            (5, null),  // NODE
            (5, null),  // SLOT
            (22, null), // DRIVER NAME
            (7, null),  // TYPE
            (9, null),  // BATCHES
            (10, null), // ITEMS
            (10, null), // BYTES
            (12, null), // LAST TRANSIT
            (0, null)   // CUSTOM REGISTERS
        );
        _driversTable.Accepting += (s, e) => OpenDriverModal();
        _driversTable.HasFocusChanged += (s, e) => UpdateFrameStyles();
        _driversFrame.Add(_driversTable);

        _devtFrame = new FrameView
        {
            X = 0,
            Y = Pos.Bottom(_driversFrame),
            Width = Dim.Fill(),
            Height = Dim.Fill(),
            CanFocus = true
        };
        _devtTable = new CockpitTableView();
        _devtTable.ConfigureColumns(
            (12, null), // TIME
            (10, null), // DRIVER ID
            (19, args => CockpitTheme.GetStatusCellScheme(args.CellValue?.ToString())), // EVENT KIND
            (7, null),  // CODE
            (9, null),  // FAILURES
            (0, null)   // DETAILS
        );
        _devtTable.HasFocusChanged += (s, e) => UpdateFrameStyles();
        _devtFrame.Add(_devtTable);

        Add(_daemonFrame, _driversFrame, _devtFrame);

        UpdateFrameStyles();
        RefreshView();
    }

    public void FocusPrimaryPane()
    {
        _driversTable.SetFocus();
        UpdateFrameStyles();
    }

    public void CyclePane(bool forward)
    {
        if (_driversTable.HasFocus)
        {
            _devtTable.SetFocus();
        }
        else
        {
            _driversTable.SetFocus();
        }
    }

    private void UpdateFrameStyles()
    {
        string drvMode = _state.DriversOnlyWithTraffic ? " [TRAFFIC ONLY]" : " [ALL SLOTS]";
        CockpitTheme.ApplyPaneFocusStyle(
            _driversFrame,
            _driversTable,
            _driversTable.HasFocus,
            $"Registered Transport Store Drivers (DRVM){drvMode} (t: toggle, Enter: inspect)",
            paneIndex: 1);

        string devtMode = _state.ErrorsOnlyDaemonEvents ? " [ERRORS & FAULTS ONLY]" : " [ALL EVENTS]";
        CockpitTheme.ApplyPaneFocusStyle(
            _devtFrame,
            _devtTable,
            _devtTable.HasFocus,
            $"Driver Circuit-Breaker & Fault Events (DEVT){devtMode} (e: toggle)",
            paneIndex: 2);
    }

    private void OpenDriverModal()
    {
        if (_displayedDrivers.Count == 0) return;
        int row = Math.Clamp(_driversTable.SelectedRow, 0, _displayedDrivers.Count - 1);
        var drv = _displayedDrivers[row];
        var dlg = new DriverDetailDialog(_obsContext, drv);
        _app.Run(dlg);
    }

    public void RefreshView()
    {
        // 1. Daemon Overview
        if (_state.HasDaemonMetrics)
        {
            var d = _state.CurrentDaemonMetrics;
            double sweepMs = (d.LastSweepDurationTicks * 1000.0) / Stopwatch.Frequency;
            double flushMs = (d.LastFlushDurationTicks * 1000.0) / Stopwatch.Frequency;

            _daemonText.Text =
                $"Node ID:       N{d.NodeId:D2}  |  Epoch: {d.CurrentEpoch:N0}  |  Active Rings: {d.ActiveRingCount}\n" +
                $"Queue Fill:    {d.MaxRingFillBps / 100.0:F1}%  |  Idle Sweeps: {d.TotalIdleSweeps:N0}  |  Total Flushes: {d.TotalFlushes:N0}\n" +
                $"Drained Total: {d.TotalBatchesDrained:N0} batches ({FormatBytes(d.TotalBytesDrained)})  |  Driver Errors: {d.DriverErrorsTotal}\n" +
                $"Sweep Latency: {sweepMs:F3}ms  |  Flush Latency: {flushMs:F3}ms  |  DEVT Drops: {_state.TotalDaemonDroppedEvents:N0}";
        }
        else
        {
            _daemonText.Text = "Egress daemon metrics currently unmapped or idle.";
        }

        // 2. Drivers Table
        var dDt = new DataTable();
        dDt.Columns.Add("NODE");
        dDt.Columns.Add("SLOT");
        dDt.Columns.Add("DRIVER NAME");
        dDt.Columns.Add("TYPE");
        dDt.Columns.Add("BATCHES");
        dDt.Columns.Add("ITEMS");
        dDt.Columns.Add("BYTES");
        dDt.Columns.Add("LAST TRANSIT");
        dDt.Columns.Add("CUSTOM REGISTERS");

        lock (_state.Lock)
        {
            _displayedDrivers = _state.DriverSlots
                .Where(drv => !_state.IsolatedNodeId.HasValue || drv.NodeId == _state.IsolatedNodeId.Value)
                .Where(drv => !_state.DriversOnlyWithTraffic || drv.BatchesProcessed > 0 || drv.ItemsProcessed > 0 || drv.BytesEgressed > 0)
                .ToList();

            foreach (var drv in _displayedDrivers)
            {
                string customRegs = $"C0:{drv.Custom0} C1:{drv.Custom1} C2:{drv.Custom2}";
                dDt.Rows.Add(
                    $"N{drv.NodeId:D2}",
                    drv.DriverId.ToString(),
                    drv.DriverName,
                    $"0x{drv.DriverTypeId:X4}",
                    drv.BatchesProcessed.ToString("N0"),
                    drv.ItemsProcessed.ToString("N0"),
                    FormatBytes(drv.BytesEgressed),
                    drv.LastTransitMs < 1.0 ? $"{drv.LastTransitMs * 1000:F0}µs" : $"{drv.LastTransitMs:F2}ms",
                    customRegs
                );
            }
        }
        TuiNavigationHelper.PreserveTableSelection(_driversTable, dDt);

        // 3. DEVT Events Table
        var eDt = new DataTable();
        eDt.Columns.Add("TIME");
        eDt.Columns.Add("DRIVER ID");
        eDt.Columns.Add("EVENT KIND");
        eDt.Columns.Add("CODE");
        eDt.Columns.Add("FAILURES");
        eDt.Columns.Add("DETAILS");

        lock (_state.Lock)
        {
            for (int i = _state.DaemonEventsBuffer.Count - 1; i >= 0; i--)
            {
                var evt = _state.DaemonEventsBuffer[i];

                if (_state.ErrorsOnlyDaemonEvents && evt.LastErrorCode == 0 && evt.ConsecutiveFailures == 0)
                {
                    continue;
                }

                if (_state.FilterDaemonDriverId.HasValue && evt.DriverId != _state.FilterDaemonDriverId.Value)
                {
                    continue;
                }

                string details;
                if (evt.Kind == DaemonEventKind.DriverFlushed)
                {
                    details = $"Flush latency: {evt.ContextData}µs (Epoch {evt.CurrentEpoch})";
                }
                else if (evt.ConsecutiveFailures > 0)
                {
                    details = $"Fault streak active: {evt.ConsecutiveFailures} failures (Code {evt.LastErrorCode})";
                }
                else if (evt.LastErrorCode != 0)
                {
                    details = $"Error code: {evt.LastErrorCode} (Context 0x{evt.ContextData:X8})";
                }
                else
                {
                    details = $"Normal (Epoch {evt.CurrentEpoch})";
                }

                eDt.Rows.Add(
                    TelemetryTimeFormatter.FormatHeartbeat(evt.TimestampTicks),
                    $"0x{evt.DriverId:X4}",
                    evt.Kind.ToString(),
                    evt.LastErrorCode.ToString(),
                    evt.ConsecutiveFailures.ToString(),
                    details
                );
                if (eDt.Rows.Count >= 100) break;
            }
        }
        TuiNavigationHelper.PreserveTableSelection(_devtTable, eDt);
    }

    protected override bool OnKeyDown(Key key)
    {
        if (key == Key.E)
        {
            _state.ErrorsOnlyDaemonEvents = !_state.ErrorsOnlyDaemonEvents;
            UpdateFrameStyles();
            RefreshView();
            return true;
        }

        if (key == Key.T)
        {
            _state.DriversOnlyWithTraffic = !_state.DriversOnlyWithTraffic;
            UpdateFrameStyles();
            RefreshView();
            return true;
        }

        return base.OnKeyDown(key);
    }

    private static string FormatBytes(ulong bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024 * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):F2} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
    }
}
