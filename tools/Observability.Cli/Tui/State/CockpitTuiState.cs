using System.Diagnostics;
using Observability.Cli.Commands.Top;
using Observability.Cli.Tui.Tabs;
using Observability.Core;
using Observability.Core.Egress;
using Observability.Core.Events;
using Observability.Core.Metrics;
using Observability.Reader.Client;
using Observability.Reader.Discovery;

namespace Observability.Cli.Tui.State;

public sealed record NodeSummaryModel(
    ushort NodeId,
    string State,
    string Heartbeat,
    bool HasDaem,
    bool HasDevt,
    bool HasDrvm,
    bool HasMetr,
    bool HasEvnt,
    int ActiveRings
);

public sealed record HighwaySummaryModel(
    byte HighwayId,
    string Health,
    string SenderName,
    int ThreadId,
    long Overruns
);

public sealed record TopologyTransitionModel(
    DateTime Timestamp,
    ushort NodeId,
    NodeTransitionType TransitionType
);

public sealed record NodeControlStateModel(
    DiagnosticLevel ActiveLevel,
    bool HasOverrides,
    string LastStatus
);

public sealed class MetricSlotModel
{
    public uint MetricTypeId { get; init; }
    public ushort OriginNodeId { get; init; }
    public byte HighwayId { get; init; }
    public string StructName { get; init; } = string.Empty;
    public string ClickHouseTable { get; init; } = string.Empty;
    public double ActiveValue { get; set; }
    public double DeltaPerSec { get; set; }
    public long LastUpdatedNs { get; set; }
    public long LastSampleTicks { get; set; }
    public MetricSnapshotFrame SnapshotFrame { get; set; }
}

public sealed record DriverSummaryModel(
    ushort NodeId,
    ushort DriverId,
    ushort DriverTypeId,
    string DriverName,
    ulong BatchesProcessed,
    ulong ItemsProcessed,
    ulong BytesEgressed,
    double LastTransitMs,
    ulong Custom0,
    ulong Custom1,
    ulong Custom2
);

public sealed record RpcAuditRecord(
    DateTime Timestamp,
    ushort NodeId,
    string Operation,
    sbyte StatusCode,
    string StatusText,
    DiagnosticLevel ActiveLevel,
    bool HasOverrides
);

public sealed class CockpitTuiState
{
    private const int MaxEventsCapacity = 2000;
    private const int MaxDaemonEventsCapacity = 500;

    public CockpitTabType ActiveTab { get; set; } = CockpitTabType.Topology;

    public bool IsPaused { get; set; }
    public bool IsHistoricalMode { get; set; }
    public ushort? IsolatedNodeId { get; set; }

    // Tier-2 Semantic Grep State
    public string DynamicGrepPattern { get; set; } = string.Empty;
    public bool GrepIgnoreCase { get; set; } = true;
    public bool GrepInvertMatch { get; set; }

    // Tier-1 Hardware EventFilterDescriptor State
    public DiagnosticLevel FilterMinLevel { get; set; } = DiagnosticLevel.Trace;
    public DiagnosticLevel FilterMaxLevel { get; set; } = DiagnosticLevel.Off;
    public byte? FilterHighwayId { get; set; }
    public uint FilterTemplateId { get; set; }
    public long FilterSinceDurationNs { get; set; }
    public ulong FilterArg0Mask { get; set; }
    public ulong FilterArg0Expected { get; set; }
    public ulong FilterArg1Mask { get; set; }
    public ulong FilterArg1Expected { get; set; }

    // Metrics Filter State
    public uint? FilterMetricTypeId { get; set; }

    // Egress Driver & DEVT Filter State
    public bool DriversOnlyWithTraffic { get; set; }
    public bool ErrorsOnlyDaemonEvents { get; set; }
    public ushort? FilterDaemonDriverId { get; set; }
    public long TotalDaemonDroppedEvents { get; set; }

    public bool HistoricalScanRequested { get; set; }
    public bool FilterRefreshRequested { get; set; }

    public ushort SelectedNodeId { get; set; }

    public List<NodeSummaryModel> DiscoveredNodes { get; } = [];
    public List<HighwaySummaryModel> ActiveHighways { get; } = [];
    public List<TopologyTransitionModel> TopologyTransitions { get; } = [];
    public Dictionary<uint, MetricSlotModel> MetricSlots { get; } = [];
    public List<DriverSummaryModel> DriverSlots { get; } = [];
    public List<EventEnvelope> EventsBuffer { get; } = [];
    public List<DaemonDiagnosticEvent> DaemonEventsBuffer { get; } = [];
    public List<RpcAuditRecord> AuditLog { get; } = [];
    public Dictionary<ushort, NodeControlStateModel> NodeControlStates { get; } = [];

    public EgressDaemonMetrics CurrentDaemonMetrics { get; set; }
    public bool HasDaemonMetrics { get; set; }

    public long TotalDroppedFrames { get; set; }
    public long TotalEventsCount { get; set; }

    public readonly Lock Lock = new();

    public void CycleFilterMinLevel()
    {
        FilterMinLevel = FilterMinLevel switch
        {
            DiagnosticLevel.Trace => DiagnosticLevel.Debug,
            DiagnosticLevel.Debug => DiagnosticLevel.Info,
            DiagnosticLevel.Info => DiagnosticLevel.Warning,
            DiagnosticLevel.Warning => DiagnosticLevel.Error,
            DiagnosticLevel.Error => DiagnosticLevel.Critical,
            _ => DiagnosticLevel.Trace
        };
    }

    public void ResetEventFilters()
    {
        FilterMinLevel = DiagnosticLevel.Trace;
        FilterMaxLevel = DiagnosticLevel.Off;
        FilterHighwayId = null;
        FilterTemplateId = 0;
        FilterSinceDurationNs = 0;
        FilterArg0Mask = 0;
        FilterArg0Expected = 0;
        FilterArg1Mask = 0;
        FilterArg1Expected = 0;
        GrepIgnoreCase = true;
        GrepInvertMatch = false;
    }

    public string FormatActiveEventFilterSummary()
    {
        var parts = new List<string>();
        if (IsolatedNodeId.HasValue) parts.Add($"Node:N{IsolatedNodeId.Value:D2}");
        if (FilterHighwayId.HasValue) parts.Add($"Hwy:H{FilterHighwayId.Value:D2}");
        if (FilterMinLevel == FilterMaxLevel && FilterMaxLevel != DiagnosticLevel.Off)
        {
            parts.Add($"Level:=={FilterMinLevel}");
        }
        else
        {
            if (FilterMinLevel != DiagnosticLevel.Trace) parts.Add($">={FilterMinLevel}");
            if (FilterMaxLevel != DiagnosticLevel.Off) parts.Add($"<={FilterMaxLevel}");
        }
        if (FilterTemplateId != 0) parts.Add($"TID:{FilterTemplateId}(0x{FilterTemplateId:X})");
        if (FilterSinceDurationNs > 0) parts.Add($"Since:{FilterSinceDurationNs / 1_000_000_000L}s");
        if (FilterArg0Mask != 0) parts.Add($"Arg0:0x{FilterArg0Expected:X}");
        if (FilterArg1Mask != 0) parts.Add($"Arg1:0x{FilterArg1Expected:X}");
        if (!GrepIgnoreCase) parts.Add("Aa:Exact");
        if (GrepInvertMatch) parts.Add("!Invert");

        return parts.Count == 0 ? "Tier1:ALL" : string.Join(" ", parts);
    }

    public void AddTopologyTransition(ushort nodeId, NodeTransitionType type, DateTime? timestamp = null)
    {
        lock (Lock)
        {
            TopologyTransitions.Insert(0, new TopologyTransitionModel(timestamp ?? DateTime.UtcNow, nodeId, type));
            if (TopologyTransitions.Count > 100)
            {
                TopologyTransitions.RemoveAt(TopologyTransitions.Count - 1);
            }
        }
    }

    public void AddEvent(in EventEnvelope env)
    {
        lock (Lock)
        {
            TotalEventsCount++;
            EventsBuffer.Add(env);
            if (EventsBuffer.Count > MaxEventsCapacity)
            {
                EventsBuffer.RemoveAt(0);
            }
        }
    }

    public void AddEvents(ReadOnlySpan<EventEnvelope> batch)
    {
        lock (Lock)
        {
            for (int i = 0; i < batch.Length; i++)
            {
                TotalEventsCount++;
                EventsBuffer.Add(batch[i]);
            }

            if (EventsBuffer.Count > MaxEventsCapacity)
            {
                EventsBuffer.RemoveRange(0, EventsBuffer.Count - MaxEventsCapacity);
            }
        }
    }

    public void ClearEvents()
    {
        lock (Lock)
        {
            EventsBuffer.Clear();
        }
    }

    public void AddDaemonEvents(ReadOnlySpan<DaemonDiagnosticEvent> batch)
    {
        lock (Lock)
        {
            for (int i = 0; i < batch.Length; i++)
            {
                DaemonEventsBuffer.Add(batch[i]);
            }

            if (DaemonEventsBuffer.Count > MaxDaemonEventsCapacity)
            {
                DaemonEventsBuffer.RemoveRange(0, DaemonEventsBuffer.Count - MaxDaemonEventsCapacity);
            }
        }
    }

    public void AddAuditRecord(RpcAuditRecord record)
    {
        lock (Lock)
        {
            AuditLog.Insert(0, record);
            if (AuditLog.Count > 100)
            {
                AuditLog.RemoveAt(AuditLog.Count - 1);
            }
            NodeControlStates[record.NodeId] = new NodeControlStateModel(
                record.ActiveLevel,
                record.HasOverrides,
                record.StatusCode >= 0 ? "OK" : $"ERR({record.StatusCode})"
            );
        }
    }
}
