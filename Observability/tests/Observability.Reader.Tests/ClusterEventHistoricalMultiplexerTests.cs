using Memory.Collections.CircularWindow;
using Observability.Core.Egress;
using Observability.Core.Events;
using Observability.Reader.Discovery;
using Observability.Reader.Filtering;
using Observability.Reader.Synchronization;
using Observability.Reader.Tests.Fixtures;

namespace Observability.Reader.Tests;

public unsafe class ClusterEventHistoricalMultiplexerTests
{
    [Fact]
    public void QueryClusterHistory_ChronologicalInterleaving_EmitsStrictDescendingOrder()
    {
        var options = CreateDiscoveryOptions(maxNodes: 2);
        using var tracker = new ClusterTopologyTracker(in options);
        var multiplexer = new ClusterEventHistoricalMultiplexer(tracker);

        using var seg0 = new MockTelemetrySegment(nodeId: 0, evntCapacity: 64);
        using var seg1 = new MockTelemetrySegment(nodeId: 1, evntCapacity: 64);

        SetupNodeSlot(tracker, slotIndex: 0, seg0);
        SetupNodeSlot(tracker, slotIndex: 1, seg1);

        // Node 0 writes: t = [10, 30, 50, 70]
        WriteEvents(ref tracker.GetSlotRef(0), 10, 30, 50, 70);

        // Node 1 writes: t = [20, 40, 60, 80]
        WriteEvents(ref tracker.GetSlotRef(1), 20, 40, 60, 80);

        Span<EventEnvelope> batch = stackalloc EventEnvelope[8];
        var tier1 = EventFilterDescriptor.CreateDefault();
        var tier2 = new EventSemanticGrepDescriptor();

        int read = multiplexer.QueryClusterHistory(batch, in tier1, in tier2, formatter: null);

        Assert.Equal(8, read);

        long[] expectedDescending = [80, 70, 60, 50, 40, 30, 20, 10];
        for (int i = 0; i < expectedDescending.Length; i++)
        {
            Assert.Equal(expectedDescending[i], batch[i].TimestampNs);
        }
    }

    [Fact]
    public void QueryClusterHistory_ShortCircuitPruning_TerminatesBackwardWalkAtMinTimestamp()
    {
        var options = CreateDiscoveryOptions(maxNodes: 2);
        using var tracker = new ClusterTopologyTracker(in options);
        var multiplexer = new ClusterEventHistoricalMultiplexer(tracker);

        using var seg0 = new MockTelemetrySegment(nodeId: 0, evntCapacity: 64);
        using var seg1 = new MockTelemetrySegment(nodeId: 1, evntCapacity: 64);

        SetupNodeSlot(tracker, slotIndex: 0, seg0);
        SetupNodeSlot(tracker, slotIndex: 1, seg1);

        // Node 0: t = [10, 30, 50, 70]
        WriteEvents(ref tracker.GetSlotRef(0), 10, 30, 50, 70);

        // Node 1: t = [20, 40, 60, 80]
        WriteEvents(ref tracker.GetSlotRef(1), 20, 40, 60, 80);

        // Filter: Cut off any event older than 45ns
        var tier1 = EventFilterDescriptor.CreateDefault();
        tier1.MinTimestampNs = 45;

        var tier2 = new EventSemanticGrepDescriptor();
        Span<EventEnvelope> batch = stackalloc EventEnvelope[8];

        int read = multiplexer.QueryClusterHistory(batch, in tier1, in tier2, formatter: null);

        // Only events >= 45 should be emitted: [80, 70, 60, 50]
        Assert.Equal(4, read);

        long[] expected = [80, 70, 60, 50];
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], batch[i].TimestampNs);
        }
    }

    [Fact]
    public void QueryClusterHistory_MaxTimestampFiltering_SkipsNewerEventsUntilThreshold()
    {
        var options = CreateDiscoveryOptions(maxNodes: 2);
        using var tracker = new ClusterTopologyTracker(in options);
        var multiplexer = new ClusterEventHistoricalMultiplexer(tracker);

        using var seg0 = new MockTelemetrySegment(nodeId: 0, evntCapacity: 64);
        using var seg1 = new MockTelemetrySegment(nodeId: 1, evntCapacity: 64);

        SetupNodeSlot(tracker, slotIndex: 0, seg0);
        SetupNodeSlot(tracker, slotIndex: 1, seg1);

        WriteEvents(ref tracker.GetSlotRef(0), 10, 30, 50, 70);
        WriteEvents(ref tracker.GetSlotRef(1), 20, 40, 60, 80);

        // Window: 25ns <= t <= 65ns -> expected: [60, 50, 40, 30]
        var tier1 = EventFilterDescriptor.CreateDefault();
        tier1.MinTimestampNs = 25;
        tier1.MaxTimestampNs = 65;

        var tier2 = new EventSemanticGrepDescriptor();
        Span<EventEnvelope> batch = stackalloc EventEnvelope[8];

        int read = multiplexer.QueryClusterHistory(batch, in tier1, in tier2, formatter: null);

        Assert.Equal(4, read);
        Assert.Equal(60, batch[0].TimestampNs);
        Assert.Equal(50, batch[1].TimestampNs);
        Assert.Equal(40, batch[2].TimestampNs);
        Assert.Equal(30, batch[3].TimestampNs);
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

        NodeSuperblockValidator.Validate(
            segment.Superblock,
            MemDefaults.DefaultExpectedMagic,
            MemDefaults.DefaultExpectedAbiVersion,
            expectedNodeId: null,
            out var partitions
        );

        byte* basePtr = segment.BasePointer;
        byte* evntPtr = basePtr + partitions.EventWindow.Offset;

        slot.EventWriteCursorPtr = (long*)evntPtr;
        slot.EventSlots = (CircularWindowSlot<EventEnvelope>*)(evntPtr + 64);
        slot.EventCapacity = segment.EvntCapacity;
        slot.EventMask = segment.EvntCapacity - 1;
        slot.EventReadCursor = 0;
    }

    private static void WriteEvents(ref NodeSlot slot, params long[] timestamps)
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

    private static ClusterDiscoveryOptions CreateDiscoveryOptions(int maxNodes) =>
        new()
        {
            SegmentPrefix = "mock_telemetry_test",
            ExpectedMagic = MemDefaults.DefaultExpectedMagic,
            ExpectedAbiVersion = MemDefaults.DefaultExpectedAbiVersion,
            MaxDiscoveredNodes = maxNodes,
            StaleThresholdSeconds = 5,
            DeadThresholdSeconds = 10,
            AutoDetachDeadNodes = false,
        };
}
