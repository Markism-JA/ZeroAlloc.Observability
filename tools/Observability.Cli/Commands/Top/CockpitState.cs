using Observability.Core.Events;
using Observability.Reader.Discovery;
using Observability.Reader.Engine;

namespace Observability.Cli.Commands.Top;

public sealed class CockpitState
{
    public const int EventBatchCapacity = 64;
    public const int MetricSweepCapacity = 128;
    public const int MaxMetricsScratch = 512;
    public const int MaxRetainedEvents = 250;

    // Viewport & Lifecycle
    public bool IsPaused { get; set; }
    public long TotalDroppedFrames { get; set; }
    public int TopologyTick { get; set; }
    public int TerminalWidth { get; set; }
    public int TerminalHeight { get; set; }
    public bool NeedsRender { get; set; } = true;

    // Navigation State
    public CockpitPanel FocusedPanel { get; set; } = CockpitPanel.Metrics;
    public CockpitViewMode ViewMode { get; set; } = CockpitViewMode.Overview;
    public ushort? IsolatedNodeId { get; set; }

    public int SelectedTransportIndex { get; set; }
    public int SelectedSenderIndex { get; set; }
    public int SelectedMetricIndex { get; set; }
    public int MetricPageIndex { get; set; }
    public int EventScrollOffset { get; set; }

    // Telemetry & Liveness Tracking
    public SenderLivenessTracker Liveness { get; } = new();
    public List<string> EventLog { get; } = new();

    // 32-bit MetricTypeId mapping
    public Dictionary<(ushort NodeId, uint MetricTypeId), MetricSlotState> MetricSlots { get; } =
        new();
    public Dictionary<ushort, (ulong Epoch, long LastProgressTimestamp)> NodeEpochHistory { get; } =
        new();

    // Scratch Buffers
    public EventEnvelope[] EventBatch { get; } = new EventEnvelope[EventBatchCapacity];
    public MetricRecord[] MetricBatch { get; } = new MetricRecord[MetricSweepCapacity];

    // Widened to uint to store 32-bit FNV-1a metric type hashes without truncation
    public uint[] ActiveTypeIdsScratch { get; } = new uint[MaxMetricsScratch];
    public ushort[] ActiveNodesScratch { get; }
    public NodeTransition[] TransitionsScratch { get; }

    public CockpitState(int maxNodes)
    {
        ActiveNodesScratch = new ushort[maxNodes];
        TransitionsScratch = new NodeTransition[maxNodes];
    }

    public void PruneDeadSendersAndMetrics()
    {
        int prunedCount = Liveness.PruneDead(out var prunedNodes);

        var deadMetricKeys = MetricSlots
            .Where(kvp =>
            {
                var senderState = Liveness.GetSenderState(
                    kvp.Key.NodeId,
                    kvp.Value.Record.Frame.HighwayId
                );
                return senderState is SenderHealthState.Dead or SenderHealthState.Disconnected
                    || prunedNodes.Contains(kvp.Key.NodeId);
            })
            .Select(kvp => kvp.Key)
            .ToList();

        foreach (var key in deadMetricKeys)
        {
            MetricSlots.Remove(key);
        }

        if (IsolatedNodeId.HasValue && prunedNodes.Contains(IsolatedNodeId.Value))
        {
            IsolatedNodeId = null;
        }

        NeedsRender = true;
    }

    public void ClearData()
    {
        EventLog.Clear();
        MetricSlots.Clear();
        EventScrollOffset = 0;
        SelectedMetricIndex = 0;
        NeedsRender = true;
    }
}
