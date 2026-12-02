using System.Diagnostics;
using Observability.Cli.Commands.Common;
using Observability.Cli.Formatting;
using Observability.Core;
using Observability.Core.Metrics;
using Observability.Reader.Discovery;
using Observability.Reader.Engine;
using Observability.Reader.Filtering;

namespace Observability.Cli.Commands.Top;

public sealed unsafe class CockpitIngestionEngine
{
    private readonly EventFilterDescriptor _baseEventFilter;
    private readonly MetricFilterDescriptor _baseMetricFilter;
    private readonly delegate* <uint, ulong, ulong, char*, int, int> _formatterPtr;

    public CockpitIngestionEngine(TopSettings settings)
    {
        _baseEventFilter = EventFilterDescriptor.CreateDefault();
        _baseEventFilter.TargetNodeId = settings.NodeId ?? 0xFFFF;
        if (settings.MinLevel != DiagnosticLevel.Off && settings.MinLevel != DiagnosticLevel.Trace)
        {
            _baseEventFilter.MinLevel = settings.MinLevel;
        }

        _baseMetricFilter = MetricFilterDescriptor.CreateDefault();
        _baseMetricFilter.TargetNodeId = settings.NodeId ?? 0xFFFF;

        _formatterPtr = &DefaultEventFormatter.Format;
    }

    public void Poll(
        CockpitState state,
        ObservabilityContext obsContext,
        ushort? filterNodeId,
        int maxRollingEvents,
        int eventsPanelWidth
    )
    {
        // 1. Ingest Topology Transitions (Track Unmaps / Detaches)
        if (++state.TopologyTick >= 10)
        {
            state.TopologyTick = 0;
            int transitions = obsContext.Session.PollTopology(state.TransitionsScratch.AsSpan());
            for (int t = 0; t < transitions; t++)
            {
                ref readonly var tr = ref state.TransitionsScratch[t];
                if (
                    tr.Transition == NodeTransitionType.Detached
                    || tr.LivenessState == NodeLivenessState.Dead
                )
                {
                    state.Liveness.MarkNodeDisconnected(tr.NodeId);
                }
            }
        }

        // 2. Refresh Sender Health States (Active -> Stale -> Dead)
        state.Liveness.RefreshStates();

        int nodeCount = obsContext.Session.GetActiveNodeIds(state.ActiveNodesScratch.AsSpan());
        var activeNodesSpan = state.ActiveNodesScratch.AsSpan(0, nodeCount);

        // 3. Ingest Events (Pulse senders on arrival)
        int readEvents = IngestEvents(state, obsContext, filterNodeId, eventsPanelWidth);

        // 4. Ingest Metric Snapshots (Track Timestamp Progression)
        int metricsUpdated = IngestMetrics(state, obsContext, activeNodesSpan, filterNodeId);

        if (metricsUpdated == 0 && state.MetricSlots.Count == 0)
        {
            metricsUpdated += SweepMutatedMetricsFallback(state, obsContext, filterNodeId);
        }

        state.NeedsRender = true;
    }

    private int IngestEvents(
        CockpitState state,
        ObservabilityContext obsContext,
        ushort? filterNodeId,
        int eventsPanelWidth
    )
    {
        var filter = _baseEventFilter;
        filter.TargetNodeId = filterNodeId ?? _baseEventFilter.TargetNodeId;

        int readEvents = obsContext.Session.ReadMergedEvents(
            state.EventBatch.AsSpan(),
            in filter,
            default,
            _formatterPtr,
            out long dropped
        );

        state.TotalDroppedFrames += dropped;

        for (int i = 0; i < readEvents; i++)
        {
            ref readonly var env = ref state.EventBatch[i];

            // Touch Sender Pulse
            state.Liveness.RecordPulse(env.NodeId, env.HighwayId, env.TimestampNs);

            state.EventLog.Add(
                CockpitView.FormatRollingEvent(in env, obsContext.Schema, eventsPanelWidth)
            );
        }

        int excess = state.EventLog.Count - CockpitState.MaxRetainedEvents;
        if (excess > 0)
        {
            state.EventLog.RemoveRange(0, excess);
        }

        return readEvents;
    }

    private static int IngestMetrics(
        CockpitState state,
        ObservabilityContext obsContext,
        ReadOnlySpan<ushort> activeEgressNodes,
        ushort? filterNodeId
    )
    {
        int updated = 0;
        long now = Stopwatch.GetTimestamp();
        Span<uint> activeTypeIds = state.ActiveTypeIdsScratch.AsSpan();

        foreach (ushort egressNodeId in activeEgressNodes)
        {
            int activeCount = obsContext.Session.GetActiveMetricTypeIds(
                egressNodeId,
                activeTypeIds
            );

            for (int i = 0; i < activeCount; i++)
            {
                uint typeId = activeTypeIds[i]; // Widen to uint (retains full 32-bit ID)

                if (
                    obsContext.Session.TryGetMetric(
                        egressNodeId,
                        typeId,
                        out MetricSnapshotFrame frame
                    )
                    && frame.MetricTypeId != 0
                    && frame.TimestampNs > 0
                    && frame.PayloadSize > 0
                )
                {
                    // Resolve origin sender directly from the frame payload header
                    ushort originNodeId = frame.NodeId;
                    byte highwayId = frame.HighwayId;

                    // Apply node isolation filter against the origin sender
                    if (filterNodeId.HasValue && originNodeId != filterNodeId.Value)
                        continue;

                    // Key metrics by true Origin Node + 32-bit MetricTypeId
                    var key = (originNodeId, typeId);

                    if (!state.MetricSlots.TryGetValue(key, out var slot))
                    {
                        slot = new MetricSlotState
                        {
                            Record = new MetricRecord(originNodeId, typeId, frame),
                            LastAdvancementTicks = now,
                            LastSeenTimestampNs = frame.TimestampNs,
                        };
                        state.MetricSlots[key] = slot;
                        updated++;
                    }
                    else
                    {
                        if (frame.TimestampNs != slot.LastSeenTimestampNs)
                        {
                            slot.LastSeenTimestampNs = frame.TimestampNs;
                            slot.LastAdvancementTicks = now;
                            slot.Record = new MetricRecord(originNodeId, typeId, frame);
                            updated++;
                        }
                    }

                    // Pulse the true Origin Sender (e.g., N30:H01)
                    state.Liveness.RecordPulse(originNodeId, highwayId, frame.TimestampNs);
                }
            }
        }

        return updated;
    }

    private int SweepMutatedMetricsFallback(
        CockpitState state,
        ObservabilityContext obsContext,
        ushort? filterNodeId
    )
    {
        var filter = _baseMetricFilter;
        filter.TargetNodeId = filterNodeId ?? _baseMetricFilter.TargetNodeId;

        int totalSwept = 0;
        int sweepPasses = 0;
        long now = Stopwatch.GetTimestamp();

        while (sweepPasses++ < 16)
        {
            int sweptMetrics = obsContext.Session.SweepMutatedMetrics(
                state.MetricBatch.AsSpan(),
                in filter
            );

            if (sweptMetrics <= 0)
                break;

            totalSwept += sweptMetrics;

            for (int i = 0; i < sweptMetrics; i++)
            {
                ref readonly var rec = ref state.MetricBatch[i];
                ushort originNodeId = rec.Frame.NodeId;
                uint typeId = rec.MetricTypeId;

                var key = (originNodeId, typeId);
                if (!state.MetricSlots.TryGetValue(key, out var slot))
                {
                    slot = new MetricSlotState
                    {
                        Record = rec with { NodeId = originNodeId },
                        LastAdvancementTicks = now,
                        LastSeenTimestampNs = rec.Frame.TimestampNs,
                    };
                    state.MetricSlots[key] = slot;
                }
                else if (rec.Frame.TimestampNs != slot.LastSeenTimestampNs)
                {
                    slot.LastSeenTimestampNs = rec.Frame.TimestampNs;
                    slot.LastAdvancementTicks = now;
                    slot.Record = rec with { NodeId = originNodeId };
                }

                state.Liveness.RecordPulse(
                    originNodeId,
                    rec.Frame.HighwayId,
                    rec.Frame.TimestampNs
                );
            }

            if (sweptMetrics < state.MetricBatch.Length)
                break;
        }

        return totalSwept;
    }
}
