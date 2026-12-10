using System.Data;
using Observability.Cli.Commands.Common;
using Observability.Cli.Tui.Modals;
using Observability.Cli.Tui.State;
using Observability.Core.Metrics;
using Observability.TelemetryManifest.Schema.Decoding;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Observability.Cli.Tui.Tabs;

public sealed class MetricsTab : View
{
    private readonly IApplication _app;
    private readonly ObservabilityContext _obsContext;
    private readonly CockpitTuiState _state;

    private readonly FrameView _schemasFrame;
    private readonly FrameView _slotsFrame;
    private readonly FrameView _fieldsFrame;

    private readonly CockpitTableView _schemasTable;
    private readonly CockpitTableView _slotsTable;
    private readonly CockpitTableView _fieldsTable;

    private List<uint> _displayedSchemaTypeIds = [];
    private List<MetricSlotModel> _displayedSlots = [];

    public MetricsTab(IApplication app, ObservabilityContext obsContext, CockpitTuiState state)
    {
        _app = app;
        _obsContext = obsContext;
        _state = state;

        Width = Dim.Fill();
        Height = Dim.Fill();
        CanFocus = true;

        _schemasFrame = new FrameView
        {
            X = 0,
            Y = 0,
            Width = Dim.Percent(38),
            Height = Dim.Fill(),
            CanFocus = true
        };
        _schemasTable = new CockpitTableView();
        _schemasTable.ConfigureColumns(
            (10, null), // TYPE
            (22, null), // STRUCT NAME
            (18, null), // TABLE
            (0, null)   // SIZE
        );
        _schemasTable.HasFocusChanged += (s, e) => UpdateFrameStyles();
        _schemasTable.Accepting += (s, e) => ToggleSchemaFilter();
        _schemasFrame.Add(_schemasTable);

        var rightContainer = new View
        {
            X = Pos.Right(_schemasFrame),
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill(),
            CanFocus = true
        };

        _slotsFrame = new FrameView
        {
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Percent(55),
            CanFocus = true
        };
        _slotsTable = new CockpitTableView();
        _slotsTable.ConfigureColumns(
            (5, null),  // NODE
            (5, null),  // HWY
            (11, null), // TYPE
            (24, null), // METRIC NAME
            (14, null), // ACTIVE VALUE (Fixed width so Pane B never jitters!)
            (0, null)   // DELTA/SEC
        );
        _slotsTable.ValueChanged += (s, e) => OnSlotSelectionChanged();
        _slotsTable.Accepting += (s, e) => OpenMetricModal();
        _slotsTable.HasFocusChanged += (s, e) => UpdateFrameStyles();
        _slotsFrame.Add(_slotsTable);

        _fieldsFrame = new FrameView
        {
            X = 0,
            Y = Pos.Bottom(_slotsFrame),
            Width = Dim.Fill(),
            Height = Dim.Fill(),
            CanFocus = true
        };
        _fieldsTable = new CockpitTableView();
        _fieldsTable.ConfigureColumns(
            (18, null), // FIELD
            (10, null), // TYPE
            (8, null),  // OFFSET
            (0, null)   // VALUE
        );
        _fieldsTable.HasFocusChanged += (s, e) => UpdateFrameStyles();
        _fieldsFrame.Add(_fieldsTable);

        rightContainer.Add(_slotsFrame, _fieldsFrame);
        Add(_schemasFrame, rightContainer);

        UpdateFrameStyles();
        RefreshView();
    }

    private void UpdateFrameStyles()
    {
        string filterSuffix = _state.FilterMetricTypeId.HasValue
            ? $" [Filter: 0x{_state.FilterMetricTypeId.Value:X4} | Enter/a: clear]"
            : " [Enter: filter by schema]";
        CockpitTheme.ApplyPaneFocusStyle(_schemasFrame, _schemasTable, _schemasTable.HasFocus, $"Registered Metric Schemas{filterSuffix}", paneIndex: 1);
        CockpitTheme.ApplyPaneFocusStyle(_slotsFrame, _slotsTable, _slotsTable.HasFocus, "Live Double-Buffered Metric Slots (Mutations & Rates)", paneIndex: 2);
        CockpitTheme.ApplyPaneFocusStyle(_fieldsFrame, _fieldsTable, _fieldsTable.HasFocus, "Selected Metric Decoded Fields", paneIndex: 3);
    }

    private void ToggleSchemaFilter()
    {
        if (_displayedSchemaTypeIds.Count == 0) return;
        int row = Math.Clamp(_schemasTable.SelectedRow, 0, _displayedSchemaTypeIds.Count - 1);
        uint typeId = _displayedSchemaTypeIds[row];
        _state.FilterMetricTypeId = _state.FilterMetricTypeId == typeId ? null : typeId;
        UpdateFrameStyles();
        RefreshView();
    }

    private void RefreshSchemasTable()
    {
        var dt = new DataTable();
        dt.Columns.Add("TYPE");
        dt.Columns.Add("STRUCT NAME");
        dt.Columns.Add("TABLE");
        dt.Columns.Add("SIZE");

        var seenTypeIds = new HashSet<uint>();
        var rows = new List<(uint TypeId, string StructName, string TableName, int PayloadSize)>();

        if (_obsContext.Schema != null)
        {
            foreach (var m in _obsContext.Schema.GetAllMetrics().OrderBy(m => m.MetricTypeId))
            {
                seenTypeIds.Add(m.MetricTypeId);
                rows.Add((m.MetricTypeId, m.StructName ?? $"Metric_0x{m.MetricTypeId:X8}", m.TableName ?? "-", m.PayloadSize));
            }
        }

        lock (_state.Lock)
        {
            foreach (var slot in _state.MetricSlots.Values.OrderBy(s => s.MetricTypeId))
            {
                if (seenTypeIds.Add(slot.MetricTypeId))
                {
                    int size = slot.SnapshotFrame.PayloadSize > 0 ? slot.SnapshotFrame.PayloadSize : 32;
                    rows.Add((slot.MetricTypeId, slot.StructName, slot.ClickHouseTable, size));
                }
            }
        }

        _displayedSchemaTypeIds = rows.Select(r => r.TypeId).ToList();
        foreach (var r in rows)
        {
            dt.Rows.Add($"0x{r.TypeId:X8}", r.StructName, r.TableName, $"{r.PayloadSize}B");
        }

        TuiNavigationHelper.PreserveTableSelection(_schemasTable, dt);
    }

    public void RefreshView()
    {
        RefreshSchemasTable();

        var dt = new DataTable();
        dt.Columns.Add("NODE");
        dt.Columns.Add("HWY");
        dt.Columns.Add("TYPE");
        dt.Columns.Add("METRIC NAME");
        dt.Columns.Add("ACTIVE VALUE");
        dt.Columns.Add("DELTA/SEC");

        lock (_state.Lock)
        {
            _displayedSlots = _state.MetricSlots.Values
                .Where(s => !_state.IsolatedNodeId.HasValue || s.OriginNodeId == _state.IsolatedNodeId.Value)
                .Where(s => !_state.FilterMetricTypeId.HasValue || s.MetricTypeId == _state.FilterMetricTypeId.Value)
                .OrderBy(s => s.MetricTypeId)
                .ToList();
        }

        foreach (var s in _displayedSlots)
        {
            string rateStr = s.DeltaPerSec >= 0 ? $"+{s.DeltaPerSec:F1}/s" : $"{s.DeltaPerSec:F1}/s";
            dt.Rows.Add(
                $"N{s.OriginNodeId:D2}",
                $"H{s.HighwayId:D2}",
                $"0x{s.MetricTypeId:X8}",
                s.StructName,
                s.ActiveValue.ToString("N2"),
                rateStr
            );
        }

        TuiNavigationHelper.PreserveTableSelection(_slotsTable, dt);
        OnSlotSelectionChanged();
    }

    private void OnSlotSelectionChanged()
    {
        var dt = new DataTable();
        dt.Columns.Add("FIELD");
        dt.Columns.Add("TYPE");
        dt.Columns.Add("OFFSET");
        dt.Columns.Add("VALUE");

        if (_displayedSlots.Count == 0)
        {
            TuiNavigationHelper.PreserveTableSelection(_fieldsTable, dt);
            return;
        }

        int row = Math.Clamp(_slotsTable.SelectedRow, 0, _displayedSlots.Count - 1);
        var slot = _displayedSlots[row];

        if (_obsContext.Schema != null && _obsContext.Schema.TryGetMetric(slot.MetricTypeId, out var metricDef) && metricDef != null)
        {
            var frame = slot.SnapshotFrame;
            int payloadLen = Math.Clamp((int)frame.PayloadSize, 0, MetricSnapshotFrame.MaxPayloadSize);
            unsafe
            {
                var span = new ReadOnlySpan<byte>(&frame.Payload[0], payloadLen);
                foreach (var f in metricDef.Fields)
                {
                    var val = MetricPayloadDecoder.DecodeField(span, f);
                    dt.Rows.Add(f.Name, f.TypeName, $"0x{f.ByteOffset:X2}", val?.ToString() ?? "<null>");
                }
            }
        }
        else
        {
            var frame = slot.SnapshotFrame;
            int payloadLen = Math.Clamp((int)frame.PayloadSize, 0, MetricSnapshotFrame.MaxPayloadSize);
            if (payloadLen >= 16)
            {
                unsafe
                {
                    ulong w0 = *(ulong*)&frame.Payload[0];
                    ulong w1 = *(ulong*)&frame.Payload[8];
                    uint u0 = *(uint*)&frame.Payload[0];
                    uint u1 = *(uint*)&frame.Payload[4];
                    dt.Rows.Add("PrimaryValue", "Float64", "0x00", slot.ActiveValue.ToString("F4"));
                    dt.Rows.Add("Word0 (UInt64)", "UInt64", "0x00", $"{w0:N0} (0x{w0:X16})");
                    dt.Rows.Add("Word1 (UInt64)", "UInt64", "0x08", $"{w1:N0} (0x{w1:X16})");
                    dt.Rows.Add("Field0 (UInt32)", "UInt32", "0x00", u0.ToString("N0"));
                    dt.Rows.Add("Field1 (UInt32)", "UInt32", "0x04", u1.ToString("N0"));
                }
            }
            else
            {
                dt.Rows.Add("ActiveValue", "Float64", "0x00", slot.ActiveValue.ToString("F4"));
                dt.Rows.Add("DeltaPerSec", "Float64", "0x08", $"{slot.DeltaPerSec:F2}/s");
            }
        }

        TuiNavigationHelper.PreserveTableSelection(_fieldsTable, dt);
    }

    private void OpenMetricModal()
    {
        if (_displayedSlots.Count == 0) return;
        int row = Math.Clamp(_slotsTable.SelectedRow, 0, _displayedSlots.Count - 1);
        var slot = _displayedSlots[row];
        var dlg = new MetricDetailDialog(_obsContext, slot);
        _app.Run(dlg);
    }

    public void FocusPrimaryPane()
    {
        _slotsTable.SetFocus();
        UpdateFrameStyles();
    }

    public void CyclePane(bool forward)
    {
        if (_schemasTable.HasFocus)
        {
            if (forward) _slotsTable.SetFocus();
            else _fieldsTable.SetFocus();
        }
        else if (_slotsTable.HasFocus)
        {
            if (forward) _fieldsTable.SetFocus();
            else _schemasTable.SetFocus();
        }
        else if (_fieldsTable.HasFocus)
        {
            if (forward) _schemasTable.SetFocus();
            else _slotsTable.SetFocus();
        }
        else
        {
            _slotsTable.SetFocus();
        }
    }

    protected override bool OnKeyDown(Key key)
    {
        if (key == Key.A)
        {
            _state.FilterMetricTypeId = null;
            UpdateFrameStyles();
            RefreshView();
            return true;
        }

        if (_slotsTable.HasFocus && (key == Key.J || key == Key.K || key == Key.CursorDown || key == Key.CursorUp || key == Key.G || key == Key.G.WithShift))
        {
            OnSlotSelectionChanged();
        }

        return base.OnKeyDown(key);
    }
}
