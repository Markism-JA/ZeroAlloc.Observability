using Memory.Collections.CircularWindow;
using Observability.Core.Egress;
using Observability.Core.Events;
using Observability.Reader.Discovery;
using Observability.Reader.Filtering;
using Observability.Reader.Synchronization;
using Observability.Reader.Tests.Fixtures;

namespace Observability.Reader.Tests;

public unsafe class ClusterEventStreamMultiplexerTests
{
    [Fact]
    public void ReadMergedLiveBatch_ChronologicalInterleaving_EmitsStrictAscendingOrder()
    {
        var options = CreateDiscoveryOptions(maxNodes: 2);
        using var tracker = new ClusterTopologyTracker(in options);
        var multiplexer = new ClusterEventStreamMultiplexer(tracker);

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

        int read = multiplexer.ReadMergedLiveBatch(
            batch,
            in tier1,
            in tier2,
            formatter: null,
            out long dropped
        );

        Assert.Equal(8, read);
        Assert.Equal(0, dropped);

        long[] expectedTimestamps = [10, 20, 30, 40, 50, 60, 70, 80];
        for (int i = 0; i < expectedTimestamps.Length; i++)
        {
            Assert.Equal(expectedTimestamps[i], batch[i].TimestampNs);
        }
    }

    [Fact]
    public void ReadMergedLiveBatch_ImbalancedDrain_ExhaustsOneNodeWhileOtherContinues()
    {
        var options = CreateDiscoveryOptions(maxNodes: 2);
        using var tracker = new ClusterTopologyTracker(in options);
        var multiplexer = new ClusterEventStreamMultiplexer(tracker);

        using var seg0 = new MockTelemetrySegment(nodeId: 0, evntCapacity: 64);
        using var seg1 = new MockTelemetrySegment(nodeId: 1, evntCapacity: 1024);

        SetupNodeSlot(tracker, slotIndex: 0, seg0);
        SetupNodeSlot(tracker, slotIndex: 1, seg1);

        // Node 0 has only 5 events
        WriteEvents(ref tracker.GetSlotRef(0), 100, 200, 300, 400, 500);

        // Node 1 has 500 events
        long[] node1Timestamps = new long[500];
        for (int i = 0; i < node1Timestamps.Length; i++)
        {
            node1Timestamps[i] = 150 + (i * 10);
        }
        WriteEvents(ref tracker.GetSlotRef(1), node1Timestamps);

        const int totalExpected = 505;
        var destination = new EventEnvelope[totalExpected];
        var tier1 = EventFilterDescriptor.CreateDefault();
        var tier2 = new EventSemanticGrepDescriptor();

        int totalRead = 0;
        Span<EventEnvelope> chunk = stackalloc EventEnvelope[64];

        while (totalRead < totalExpected)
        {
            int read = multiplexer.ReadMergedLiveBatch(
                chunk,
                in tier1,
                in tier2,
                formatter: null,
                out long dropped
            );

            Assert.Equal(0, dropped);
            if (read == 0)
                break;

            chunk[..read].CopyTo(destination.AsSpan(totalRead));
            totalRead += read;
        }

        Assert.Equal(totalExpected, totalRead);

        // Verify strictly monotonic ordering across the entire merged run
        for (int i = 1; i < destination.Length; i++)
        {
            Assert.True(
                destination[i].TimestampNs >= destination[i - 1].TimestampNs,
                $"Out-of-order event at index {i}: {destination[i].TimestampNs} < {destination[i - 1].TimestampNs}"
            );
        }
    }

    [Fact]
    public void ReadMergedLiveBatch_FilterBeforeMergePruning_DiscardsNonMatchingNodeBeforeHeap()
    {
        var options = CreateDiscoveryOptions(maxNodes: 2);
        using var tracker = new ClusterTopologyTracker(in options);
        var multiplexer = new ClusterEventStreamMultiplexer(tracker);

        using var seg0 = new MockTelemetrySegment(nodeId: 0, evntCapacity: 64);
        using var seg1 = new MockTelemetrySegment(nodeId: 1, evntCapacity: 64);

        SetupNodeSlot(tracker, slotIndex: 0, seg0);
        SetupNodeSlot(tracker, slotIndex: 1, seg1);

        // Node 0 writes t = [10, 30, 50]
        WriteEvents(ref tracker.GetSlotRef(0), 10, 30, 50);

        // Node 1 writes t = [20, 40, 60]
        WriteEvents(ref tracker.GetSlotRef(1), 20, 40, 60);

        // Filter targeting exclusively Node 1
        var tier1 = EventFilterDescriptor.CreateDefault();
        tier1.TargetNodeId = 1;

        var tier2 = new EventSemanticGrepDescriptor();
        Span<EventEnvelope> batch = stackalloc EventEnvelope[8];

        int read = multiplexer.ReadMergedLiveBatch(
            batch,
            in tier1,
            in tier2,
            formatter: null,
            out long dropped
        );

        // Only Node 1's 3 events should be returned
        Assert.Equal(3, read);
        Assert.Equal(0, dropped);

        Assert.Equal(20, batch[0].TimestampNs);
        Assert.Equal(40, batch[1].TimestampNs);
        Assert.Equal(60, batch[2].TimestampNs);

        // Verify Node 0's events were pruned at the node reader boundary
        Assert.Equal(3, tracker.GetSlotRef(0).EventReadCursor);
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
