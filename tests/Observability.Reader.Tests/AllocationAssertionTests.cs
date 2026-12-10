using Memory.Collections.CircularWindow;
using Observability.Core.Egress;
using Observability.Core.Events;
using Observability.Reader.Discovery;
using Observability.Reader.Filtering;
using Observability.Reader.Synchronization;
using Observability.Reader.Tests.Fixtures;

namespace Observability.Reader.Tests;

[CollectionDefinition("NonParallelAllocationTests", DisableParallelization = true)]
public class NonParallelCollectionDefinition { }

[Collection("NonParallelAllocationTests")]
public unsafe class AllocationAssertionTests
{
    private struct HistoricalQueryContext
    {
        public ClusterTopologyTracker Tracker;
        public ClusterEventHistoricalMultiplexer Multiplexer;
        public EventFilterDescriptor Tier1;
        public EventSemanticGrepDescriptor Tier2;
    }

    [Fact]
    public void ClusterHistoricalMultiplexer_QueryClusterHistory_AllocatesZeroBytes()
    {
        var options = CreateDiscoveryOptions(maxNodes: 2);
        using var tracker = new ClusterTopologyTracker(in options);
        var multiplexer = new ClusterEventHistoricalMultiplexer(tracker);

        using var seg0 = new MockTelemetrySegment(nodeId: 0, evntCapacity: 256);
        using var seg1 = new MockTelemetrySegment(nodeId: 1, evntCapacity: 256);

        SetupNodeSlot(tracker, slotIndex: 0, seg0);
        SetupNodeSlot(tracker, slotIndex: 1, seg1);

        Span<long> s0 = [10, 30, 50, 70];
        Span<long> s1 = [20, 40, 60, 80];
        WriteEvents(ref tracker.GetSlotRef(0), s0);
        WriteEvents(ref tracker.GetSlotRef(1), s1);

        var ctx = new HistoricalQueryContext
        {
            Tracker = tracker,
            Multiplexer = multiplexer,
            Tier1 = EventFilterDescriptor.CreateDefault(),
            Tier2 = new EventSemanticGrepDescriptor(),
        };
        ctx.Tier1.MinTimestampNs = 25;
        ctx.Tier1.MaxTimestampNs = 65;

        // Pre-validate correctness outside the allocation measurement
        Span<EventEnvelope> verifyBatch = stackalloc EventEnvelope[8];
        int initialRead = ctx.Multiplexer.QueryClusterHistory(
            verifyBatch,
            in ctx.Tier1,
            in ctx.Tier2,
            formatter: null
        );
        Assert.Equal(4, initialRead);

        // Run isolated zero-alloc measurement
        AllocationAssert.AssertZeroAlloc(
            ref ctx,
            static (ref HistoricalQueryContext c) =>
            {
                Span<EventEnvelope> batch = stackalloc EventEnvelope[8];
                int read = c.Multiplexer.QueryClusterHistory(
                    batch,
                    in c.Tier1,
                    in c.Tier2,
                    formatter: null
                );

                if (read != 4)
                {
                    throw new InvalidOperationException($"Expected 4 events, got {read}");
                }
            }
        );
    }

    private struct StreamBatchContext
    {
        public ClusterTopologyTracker Tracker;
        public ClusterEventStreamMultiplexer Multiplexer;
        public EventFilterDescriptor Tier1;
        public EventSemanticGrepDescriptor Tier2;
        public int Iteration;
    }

    [Fact]
    public void ClusterStreamMultiplexer_ReadMergedLiveBatch_AllocatesZeroBytes()
    {
        var options = CreateDiscoveryOptions(maxNodes: 2);
        using var tracker = new ClusterTopologyTracker(in options);
        var multiplexer = new ClusterEventStreamMultiplexer(tracker);

        using var seg0 = new MockTelemetrySegment(nodeId: 0, evntCapacity: 512);
        using var seg1 = new MockTelemetrySegment(nodeId: 1, evntCapacity: 512);

        SetupNodeSlot(tracker, slotIndex: 0, seg0);
        SetupNodeSlot(tracker, slotIndex: 1, seg1);

        var ctx = new StreamBatchContext
        {
            Tracker = tracker,
            Multiplexer = multiplexer,
            Tier1 = EventFilterDescriptor.CreateDefault(),
            Tier2 = new EventSemanticGrepDescriptor(),
            Iteration = 0,
        };

        AllocationAssert.AssertZeroAlloc(
            ref ctx,
            static (ref StreamBatchContext c) =>
            {
                Span<long> s0 = stackalloc long[2];
                Span<long> s1 = stackalloc long[2];

                s0[0] = (c.Iteration * 10) + 1;
                s0[1] = (c.Iteration * 10) + 3;
                WriteEvents(ref c.Tracker.GetSlotRef(0), s0);

                s1[0] = (c.Iteration * 10) + 2;
                s1[1] = (c.Iteration * 10) + 4;
                WriteEvents(ref c.Tracker.GetSlotRef(1), s1);

                Span<EventEnvelope> batch = stackalloc EventEnvelope[32];
                int read = c.Multiplexer.ReadMergedLiveBatch(
                    batch,
                    in c.Tier1,
                    in c.Tier2,
                    formatter: null,
                    out _
                );

                if (read != 4)
                {
                    throw new InvalidOperationException($"Expected 4 events, got {read}");
                }

                c.Iteration++;
            }
        );
    }

    private struct TopologyPollContext
    {
        public ClusterTopologyTracker Tracker;
    }

    [Fact]
    public void ClusterTopologyTracker_PollTopology_SteadyState_AllocatesZeroBytes()
    {
        var options = CreateDiscoveryOptions(maxNodes: 1, staleSec: 30, deadSec: 60);
        using var tracker = new ClusterTopologyTracker(in options);
        using var fixture = new ShmTelemetryFixture(options.SegmentPrefix, nodeId: 1);

        Span<NodeTransition> transitions = stackalloc NodeTransition[4];

        fixture.Session.BeatHeartbeat();
        int initialCount = tracker.PollTopology(transitions);
        Assert.Equal(1, initialCount);

        var ctx = new TopologyPollContext { Tracker = tracker };

        AllocationAssert.AssertZeroAlloc(
            ref ctx,
            static (ref TopologyPollContext c) =>
            {
                Span<NodeTransition> t = stackalloc NodeTransition[4];
                int count = c.Tracker.PollTopology(t);

                if (count != 0)
                {
                    throw new InvalidOperationException(
                        $"Expected 0 transitions in steady state, got {count}"
                    );
                }
            }
        );
    }

    private static void SetupNodeSlot(
        ClusterTopologyTracker tracker,
        int slotIndex,
        MockTelemetrySegment segment
    )
    {
        ref var slot = ref tracker.GetSlotRef(slotIndex);
        slot.IsOccupied = true;
        slot.NodeId = segment.Superblock->NodeId;
        slot.CreatedTimestampTicks = segment.Superblock->CreatedTimestampTicks;
        slot.Liveness = NodeLivenessState.Active;
        slot.Superblock = segment.Superblock;

        NodeSuperblockValidator.Validate(
            segment.Superblock,
            MemDefaults.DefaultExpectedMagic,
            MemDefaults.DefaultExpectedAbiVersion,
            expectedNodeId: null,
            out var partitions
        );

        slot.Partitions = partitions;
        byte* basePtr = segment.BasePointer;

        slot.DaemonMetrics = (EgressDaemonMetrics*)(basePtr + partitions.DaemonMetrics.Offset);

        byte* devtPtr = basePtr + partitions.DaemonEvents.Offset;
        slot.DaemonEventWriteCursorPtr = (long*)devtPtr;
        slot.DaemonEventSlots = (DaemonDiagnosticEvent*)(devtPtr + 64);
        slot.DaemonEventCapacity = segment.DevtCapacity;
        slot.DaemonEventMask = segment.DevtCapacity - 1;
        slot.DaemonEventReadCursor = 0;

        byte* metrPtr = basePtr + partitions.MetricSlab.Offset;
        slot.MetricSlots = (DoubleBufferedSlot*)metrPtr;
        slot.MetricSlotCount = segment.MetricSlotCount;

        byte* evntPtr = basePtr + partitions.EventWindow.Offset;
        slot.EventWriteCursorPtr = (long*)evntPtr;
        slot.EventSlots = (CircularWindowSlot<EventEnvelope>*)(evntPtr + 64);
        slot.EventCapacity = segment.EvntCapacity;
        slot.EventMask = segment.EvntCapacity - 1;
        slot.EventReadCursor = 0;
    }

    private static void WriteEvents(ref NodeSlot slot, ReadOnlySpan<long> timestamps)
    {
        for (int i = 0; i < timestamps.Length; i++)
        {
            long cursor = *slot.EventWriteCursorPtr;
            int idx = (int)(cursor & slot.EventMask);
            slot.EventSlots[idx].Value = new EventEnvelope
            {
                TimestampNs = timestamps[i],
                TemplateId = 1,
            };
            slot.EventSlots[idx].Sequence = cursor;
            *slot.EventWriteCursorPtr = cursor + 1;
        }
    }

    private static ClusterDiscoveryOptions CreateDiscoveryOptions(
        int maxNodes,
        int staleSec = 5,
        int deadSec = 10,
        bool autoDetach = false
    ) =>
        new()
        {
            SegmentPrefix = "mock_telemetry_test",
            ExpectedMagic = MemDefaults.DefaultExpectedMagic,
            ExpectedAbiVersion = MemDefaults.DefaultExpectedAbiVersion,
            MaxDiscoveredNodes = maxNodes,
            StaleThresholdSeconds = staleSec,
            DeadThresholdSeconds = deadSec,
            AutoDetachDeadNodes = autoDetach,
        };
}
