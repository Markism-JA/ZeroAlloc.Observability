using Memory.Collections.CircularWindow;
using Observability.Core.Egress;
using Observability.Core.Events;
using Observability.Reader.Discovery;
using Observability.Reader.Filtering;
using Observability.Reader.Tests.Fixtures;

namespace Observability.Reader.Tests;

public unsafe class EventStreamReaderTests
{
    [Fact]
    public void ReadLiveBatch_UncommittedSlot_HaltsDrainWithoutAdvancingCursor()
    {
        using var fixture = new MockTelemetrySegment(evntCapacity: 64);
        var partitions = GetPartitions(fixture);

        var slot = CreateTestNodeSlot(fixture, partitions);
        var reader = slot.CreateEventReader();

        // Simulate the writer advancing cursor to 1, but NOT committing slot.Sequence
        *slot.EventWriteCursorPtr = 1;
        slot.EventSlots[0].Sequence = -1; // Uncommitted sentinel

        Span<EventEnvelope> batch = stackalloc EventEnvelope[16];
        var tier1 = EventFilterDescriptor.CreateDefault();
        var tier2 = new EventSemanticGrepDescriptor();

        int read = reader.ReadLiveBatch(
            batch,
            in tier1,
            in tier2,
            formatter: null,
            out long dropped
        );

        Assert.Equal(0, read);
        Assert.Equal(0, dropped);
        Assert.Equal(0, reader.ReadCursor); // Reader must stop at slot 0
    }

    [Fact]
    public void ReadLiveBatch_LapOverrun_SnapsCursorAndReportsDroppedFrames()
    {
        const int capacity = 64;
        using var fixture = new MockTelemetrySegment(evntCapacity: capacity);
        var partitions = GetPartitions(fixture);

        var slot = CreateTestNodeSlot(fixture, partitions);
        var reader = slot.CreateEventReader();

        // Write 100 events into a 64-slot ring (36 events overwritten)
        for (long i = 0; i < 100; i++)
        {
            int idx = (int)(i & (capacity - 1));
            slot.EventSlots[idx].Value = new EventEnvelope
            {
                TimestampNs = i * 1000,
                TemplateId = 1,
            };
            slot.EventSlots[idx].Sequence = i;
        }
        *slot.EventWriteCursorPtr = 100;

        Span<EventEnvelope> batch = stackalloc EventEnvelope[64];
        var tier1 = EventFilterDescriptor.CreateDefault();
        var tier2 = new EventSemanticGrepDescriptor();

        int read = reader.ReadLiveBatch(
            batch,
            in tier1,
            in tier2,
            formatter: null,
            out long dropped
        );

        // Expected: 100 - 64 = 36 dropped frames
        Assert.Equal(36, dropped);
        Assert.Equal(64, read);
        Assert.Equal(100, reader.ReadCursor);

        // The first read event should snap to cursor 36
        Assert.Equal(36 * 1000, batch[0].TimestampNs);
        Assert.Equal(99 * 1000, batch[63].TimestampNs);
    }

    [Fact]
    public void QueryHistorical_MinTimestampCutoff_ShortCircuitsBackwardWalk()
    {
        const int capacity = 64;
        using var fixture = new MockTelemetrySegment(evntCapacity: capacity);
        var partitions = GetPartitions(fixture);

        var slot = CreateTestNodeSlot(fixture, partitions);
        var reader = slot.CreateEventReader();

        // Populate events with monotonically increasing timestamps: 100, 200, 300 ... 1000
        for (long i = 0; i < 10; i++)
        {
            slot.EventSlots[i].Value = new EventEnvelope { TimestampNs = (i + 1) * 100 };
            slot.EventSlots[i].Sequence = i;
        }
        *slot.EventWriteCursorPtr = 10;

        Span<EventEnvelope> dest = stackalloc EventEnvelope[10];
        var tier1 = EventFilterDescriptor.CreateDefault();
        tier1.MinTimestampNs = 600; // Only want events >= 600
        var tier2 = new EventSemanticGrepDescriptor();

        int read = reader.QueryHistorical(dest, in tier1, in tier2, formatter: null);

        // Events returned in descending order: 1000, 900, 800, 700, 600 -> Total 5
        Assert.Equal(5, read);
        Assert.Equal(1000, dest[0].TimestampNs);
        Assert.Equal(600, dest[4].TimestampNs);
    }

    private static NodePartitionMap GetPartitions(MockTelemetrySegment fixture)
    {
        NodeSuperblockValidator.Validate(
            fixture.Superblock,
            MemDefaults.DefaultExpectedMagic,
            MemDefaults.DefaultExpectedAbiVersion,
            expectedNodeId: null,
            out var partitions
        );
        return partitions;
    }

    private static NodeSlot CreateTestNodeSlot(
        MockTelemetrySegment fixture,
        NodePartitionMap partitions
    )
    {
        byte* basePtr = fixture.BasePointer;
        byte* evntPtr = basePtr + partitions.EventWindow.Offset;

        return new NodeSlot
        {
            IsOccupied = true,
            NodeId = fixture.Superblock->NodeId,
            EventWriteCursorPtr = (long*)evntPtr,
            EventSlots = (CircularWindowSlot<EventEnvelope>*)(evntPtr + 64),
            EventCapacity = fixture.EvntCapacity,
            EventMask = fixture.EvntCapacity - 1,
            EventReadCursor = 0,
        };
    }
}
