using System.Data;
using Observability.Cli.Commands.Common;
using Observability.Cli.Tui.Modals;
using Observability.Cli.Tui.State;
using Observability.Core;
using Observability.Core.Events;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Observability.Cli.Tui.Tabs;

public sealed class EventsTab : View
{
    private readonly IApplication _app;
    private readonly ObservabilityContext _obsContext;
    private readonly CockpitTuiState _state;

    private readonly FrameView _searchFrame;
    private readonly FrameView _eventsFrame;
    private readonly CockpitTableView _eventsTable;
    private readonly TextField _grepField;
    private readonly Label _modeLabel;

    private List<EventEnvelope> _displayedEvents = [];
    private (long TimestampNs, uint TemplateId, ulong Arg0)? _scrollLockedEvent;

    public EventsTab(IApplication app, ObservabilityContext obsContext, CockpitTuiState state)
    {
        _app = app;
        _obsContext = obsContext;
        _state = state;

        Width = Dim.Fill();
        Height = Dim.Fill();
        CanFocus = true;

        // 1. Top Search & Filter Bar
        _searchFrame = new FrameView
        {
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = 3,
            CanFocus = true
        };

        var filterLabel = new Label { Text = "Grep (/):", X = 1, Y = 0, CanFocus = false };
        _grepField = new TextField
        {
            Text = _state.DynamicGrepPattern,
            X = 11,
            Y = 0,
            Width = Dim.Percent(42)
        };
        _grepField.SetScheme(CockpitTheme.InputFieldScheme);

        _grepField.TextChanged += (s, e) =>
        {
            _state.DynamicGrepPattern = _grepField.Text?.ToString() ?? string.Empty;
            RefreshView();
        };
        _grepField.KeyDown += (s, k) =>
        {
            if (k == Key.Esc || k == Key.Enter)
            {
                _eventsTable!.SetFocus();
                k.Handled = true;
            }
        };
        _grepField.HasFocusChanged += (s, e) => UpdateSearchFrameStyle();

        _modeLabel = new Label
        {
            Text = FormatFilterBanner(),
            X = Pos.Right(_grepField) + 2,
            Y = 0,
            Width = Dim.Fill(),
            CanFocus = false
        };

        _searchFrame.Add(filterLabel, _grepField, _modeLabel);

        // 2. Events Stream Table
        _eventsFrame = new FrameView
        {
            X = 0,
            Y = 3,
            Width = Dim.Fill(),
            Height = Dim.Fill(),
            CanFocus = true
        };

        _eventsTable = new CockpitTableView();
        _eventsTable.ConfigureColumns(
            (23, null), // TIMESTAMP (UTC)
            (8, null),  // NODE:HWY
            (8, args => CockpitTheme.GetSeverityCellScheme(args.CellValue?.ToString())), // LEVEL (Color-coded!)
            (22, null), // EVENT METHOD / TID
            (0, null)   // MESSAGE / ARGUMENTS (Expands to fill)
        );
        _eventsTable.Accepting += (s, e) => OpenEventModal();
        _eventsTable.ValueChanged += (s, e) => OnEventSelectionChanged();
        _eventsTable.HasFocusChanged += (s, e) => UpdateEventsFrameStyle();
        _eventsFrame.Add(_eventsTable);

        Add(_searchFrame, _eventsFrame);

        UpdateSearchFrameStyle();
        UpdateEventsFrameStyle();
        RefreshView();
    }

    public void FocusPrimaryPane()
    {
        _eventsTable.SetFocus();
        UpdateSearchFrameStyle();
        UpdateEventsFrameStyle();
    }

    public void CyclePane(bool forward)
    {
        if (_eventsTable.HasFocus)
        {
            _grepField.SetFocus();
        }
        else
        {
            _eventsTable.SetFocus();
        }
    }

    private void OnEventSelectionChanged()
    {
        int row = _eventsTable.SelectedRow;
        if (row <= 0 || _displayedEvents.Count == 0)
        {
            _scrollLockedEvent = null;
        }
        else if (row < _displayedEvents.Count)
        {
            var env = _displayedEvents[row];
            _scrollLockedEvent = (env.TimestampNs, env.TemplateId, env.Arg0);
        }
        UpdateEventsFrameStyle();
    }

    private void UpdateSearchFrameStyle()
    {
        CockpitTheme.ApplyPaneFocusStyle(
            _searchFrame,
            null,
            _grepField.HasFocus,
            "Search & Grep Filter ([/] focus, [f] filter modal, [s] severity, [i] case, [v] invert)",
            paneIndex: 2);
        _grepField.SetScheme(CockpitTheme.InputFieldScheme);
    }

    private void UpdateEventsFrameStyle()
    {
        string mode = _state.IsHistoricalMode
            ? "Cluster Historical Event Window (QueryClusterHistory Newest -> Oldest)"
            : "Cluster Events Stream (Forward Ring Ingestion)";
        string tailBadge = _scrollLockedEvent.HasValue && _eventsTable.SelectedRow > 0
            ? $" [SCROLL-LOCKED @ #{_eventsTable.SelectedRow + 1} — g/Home: Follow Tail]"
            : " [TAIL FOLLOW]";
        CockpitTheme.ApplyPaneFocusStyle(_eventsFrame, _eventsTable, _eventsTable.HasFocus, $"{mode}{tailBadge}", paneIndex: 1);
    }

    private string FormatFilterBanner()
    {
        string streamMode = _state.IsHistoricalMode ? "[HISTORICAL]" : "[LIVE]";
        return $"{streamMode} {_state.FormatActiveEventFilterSummary()}";
    }

    public void FocusGrep()
    {
        _grepField.SetFocus();
        UpdateSearchFrameStyle();
        UpdateEventsFrameStyle();
    }

    public void ToggleHistoryMode()
    {
        _state.IsHistoricalMode = !_state.IsHistoricalMode;
        if (_state.IsHistoricalMode)
        {
            _state.HistoricalScanRequested = true;
        }
        _modeLabel.Text = FormatFilterBanner();
        UpdateEventsFrameStyle();
    }

    public void RefreshView()
    {
        _modeLabel.Text = FormatFilterBanner();

        var dt = new DataTable();
        dt.Columns.Add("TIMESTAMP (UTC)");
        dt.Columns.Add("NODE:HWY");
        dt.Columns.Add("LEVEL");
        dt.Columns.Add("EVENT METHOD / TID");
        dt.Columns.Add("MESSAGE / ARGUMENTS");

        List<EventEnvelope> snapshot;
        lock (_state.Lock)
        {
            snapshot = new List<EventEnvelope>(_state.EventsBuffer);
        }

        string filter = _state.DynamicGrepPattern;
        bool hasFilter = !string.IsNullOrWhiteSpace(filter);
        var comparison = _state.GrepIgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        long minTimestampNs = 0;
        if (_state.FilterSinceDurationNs > 0)
        {
            long nowNs = (DateTimeOffset.UtcNow.Ticks - DateTimeOffset.UnixEpoch.Ticks) * 100L;
            if (snapshot.Count > 0)
            {
                long latestEventNs = snapshot[^1].TimestampNs;
                if (latestEventNs > 0 && latestEventNs < 500_000_000_000_000_000L)
                {
                    nowNs = latestEventNs;
                }
            }
            minTimestampNs = Math.Max(0, nowNs - _state.FilterSinceDurationNs);
        }

        _displayedEvents = new List<EventEnvelope>(Math.Min(snapshot.Count, 200));

        byte lowerSyslogBound = _state.FilterMaxLevel != DiagnosticLevel.Off ? (byte)_state.FilterMaxLevel : (byte)0;
        byte upperSyslogBound = _state.FilterMinLevel != DiagnosticLevel.Off ? (byte)_state.FilterMinLevel : (byte)0;
        if (lowerSyslogBound > 0 && upperSyslogBound > 0 && lowerSyslogBound > upperSyslogBound)
        {
            (lowerSyslogBound, upperSyslogBound) = (upperSyslogBound, lowerSyslogBound);
        }

        for (int i = snapshot.Count - 1; i >= 0; i--)
        {
            var env = snapshot[i];

            string ts = FormatTime(env.TimestampNs);
            var diagLevel = (DiagnosticLevel)env.Level;
            string levelName = diagLevel.ToString().ToUpperInvariant();
            string levelBadge = CockpitTheme.FormatSeverityBadge(diagLevel);

            string methodName = $"TID:{env.TemplateId}";
            string msg = $"0x{env.Arg0:X16} 0x{env.Arg1:X16}";

            if (_obsContext.Schema != null && _obsContext.Schema.TryGetEvent(env.TemplateId, out var def) && def != null)
            {
                methodName = def.MethodName ?? methodName;
                msg = _obsContext.Schema.FormatEvent(env.TemplateId, env.Arg0, env.Arg1) ?? msg;
            }

            // Evaluate combined Tier-1 + Tier-2 criteria
            bool matches = true;
            if (_state.IsolatedNodeId.HasValue && env.NodeId != _state.IsolatedNodeId.Value) matches = false;
            else if (_state.FilterHighwayId.HasValue && env.HighwayId != _state.FilterHighwayId.Value) matches = false;
            else if (_state.FilterTemplateId != 0 && env.TemplateId != _state.FilterTemplateId) matches = false;
            else if (upperSyslogBound > 0 && env.Level != 0 && env.Level > upperSyslogBound) matches = false;
            else if (lowerSyslogBound > 0 && env.Level != 0 && env.Level < lowerSyslogBound) matches = false;
            else if (minTimestampNs > 0 && env.TimestampNs < minTimestampNs) matches = false;
            else if (_state.FilterArg0Mask != 0 && (env.Arg0 & _state.FilterArg0Mask) != (_state.FilterArg0Expected & _state.FilterArg0Mask)) matches = false;
            else if (_state.FilterArg1Mask != 0 && (env.Arg1 & _state.FilterArg1Mask) != (_state.FilterArg1Expected & _state.FilterArg1Mask)) matches = false;
            else if (hasFilter)
            {
                matches = methodName.Contains(filter, comparison)
                          || msg.Contains(filter, comparison)
                          || levelName.Contains(filter, comparison)
                          || $"N{env.NodeId:D2}:H{env.HighwayId:D2}".Contains(filter, comparison);
            }

            if (_state.GrepInvertMatch)
            {
                matches = !matches;
            }

            if (!matches) continue;

            _displayedEvents.Add(env);
            dt.Rows.Add(ts, $"N{env.NodeId:D2}:H{env.HighwayId:D2}", levelBadge, methodName, msg);

            if (dt.Rows.Count >= 200) break;
        }

        int? anchoredRowIdx = null;
        if (_scrollLockedEvent.HasValue)
        {
            var target = _scrollLockedEvent.Value;
            for (int idx = 0; idx < _displayedEvents.Count; idx++)
            {
                var e = _displayedEvents[idx];
                if (e.TimestampNs == target.TimestampNs && e.TemplateId == target.TemplateId && e.Arg0 == target.Arg0)
                {
                    anchoredRowIdx = idx;
                    break;
                }
            }
        }

        TuiNavigationHelper.PreserveTableSelection(_eventsTable, dt, anchoredRowIdx);
        UpdateEventsFrameStyle();
    }

    private void OpenEventModal()
    {
        if (_displayedEvents.Count == 0) return;
        int row = Math.Clamp(_eventsTable.SelectedRow, 0, _displayedEvents.Count - 1);
        var env = _displayedEvents[row];
        var dlg = new EventDetailDialog(_obsContext, _state, in env);
        _app.Run(dlg);
        RefreshView();
    }

    protected override bool OnKeyDown(Key key)
    {
        if (_grepField.HasFocus)
        {
            return base.OnKeyDown(key);
        }

        if (key == Key.L || key == Key.S)
        {
            _state.CycleFilterMinLevel();
            RefreshView();
            return true;
        }

        if (key == Key.I)
        {
            _state.GrepIgnoreCase = !_state.GrepIgnoreCase;
            RefreshView();
            return true;
        }

        if (key == Key.V)
        {
            _state.GrepInvertMatch = !_state.GrepInvertMatch;
            RefreshView();
            return true;
        }

        return base.OnKeyDown(key);
    }

    private static string FormatTime(long timestampNs)
    {
        if (timestampNs <= 0) return "----/--/-- --:--:--.---";
        long unixTicks = timestampNs / 100;
        long totalTicks = unixTicks > 500_000_000_000_000_000L ? unixTicks : DateTime.UnixEpoch.Ticks + unixTicks;
        if (totalTicks < DateTimeOffset.MinValue.Ticks || totalTicks > DateTimeOffset.MaxValue.Ticks)
            return $"{timestampNs}";
        return new DateTimeOffset(totalTicks, TimeSpan.Zero).ToString("yyyy-MM-dd HH:mm:ss.fff");
    }
}
