using System.Runtime.InteropServices;
using Observability.Core.Egress;
using Observability.Core.Metrics;
using Observability.Reader.Engine;

namespace Observability.Reader.Tests;

public unsafe class DoubleBufferReaderTests
{
    [Fact]
    public void TryRead_NullSlot_ReturnsFalse()
    {
        bool success = DoubleBufferReader.TryRead(null, out _);
        Assert.False(success);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(-100)]
    public void TryRead_UninitializedOrInvalidActiveIndex_ReturnsFalse(int invalidIndex)
    {
        var slot = (DoubleBufferedSlot*)NativeMemory.AllocZeroed((nuint)sizeof(DoubleBufferedSlot));

        try
        {
            slot->ActiveIndex = invalidIndex;
            slot->Sequence = 0; // Even quiescent sequence

            bool success = DoubleBufferReader.TryRead(slot, out _);

            Assert.False(success);
        }
        finally
        {
            NativeMemory.Free(slot);
        }
    }

    [Fact]
    public void TryRead_OddSequenceCounter_IndicatesWriteInProgressAndRetriesOrFails()
    {
        var slot = (DoubleBufferedSlot*)NativeMemory.AllocZeroed((nuint)sizeof(DoubleBufferedSlot));

        try
        {
            slot->ActiveIndex = 0;
            slot->Sequence = 1; // Odd indicates write actively in flight

            bool success = DoubleBufferReader.TryRead(slot, out _, maxRetries: 2);

            Assert.False(success);
        }
        finally
        {
            NativeMemory.Free(slot);
        }
    }

    [Fact]
    public void TryRead_ValidActiveIndex_ReadsRespectiveBuffer()
    {
        var slot = (DoubleBufferedSlot*)NativeMemory.AllocZeroed((nuint)sizeof(DoubleBufferedSlot));

        try
        {
            slot->BufferA = new MetricSnapshotFrame
            {
                MetricTypeId = 0x305D1556U,
                TimestampNs = 1_000_000,
                HighwayId = 1,
                PayloadSize = 24,
            };
            slot->BufferB = new MetricSnapshotFrame
            {
                MetricTypeId = 0xD0066128U,
                TimestampNs = 2_000_000,
                HighwayId = 2,
                PayloadSize = 24,
            };

            slot->Sequence = 0;
            slot->ActiveIndex = 0;
            Assert.True(DoubleBufferReader.TryRead(slot, out var frame0));
            Assert.Equal(0x305D1556U, frame0.MetricTypeId);
            Assert.Equal(1_000_000, frame0.TimestampNs);
            Assert.Equal(1, frame0.HighwayId);

            slot->Sequence = 2;
            slot->ActiveIndex = 1;
            Assert.True(DoubleBufferReader.TryRead(slot, out var frame1));
            Assert.Equal(0xD0066128U, frame1.MetricTypeId);
            Assert.Equal(2_000_000, frame1.TimestampNs);
            Assert.Equal(2, frame1.HighwayId);
        }
        finally
        {
            NativeMemory.Free(slot);
        }
    }

    [Fact]
    public void TryReadMetric_MatchesViaEmbeddedRegistry_InConstantTime()
    {
        const int slotCount = 8;
        nuint slotsBytes = (nuint)(slotCount * sizeof(DoubleBufferedSlot));
        nuint slabBytes = MetricSlabLayout.RegistryBytes + slotsBytes;

        byte* slab = (byte*)NativeMemory.AllocZeroed(slabBytes);

        try
        {
            var registry = MetricRegistry.BindReadOnly(slab);
            var slots = (DoubleBufferedSlot*)(slab + MetricSlabLayout.RegistryBytes);

            for (int i = 0; i < slotCount; i++)
            {
                slots[i].ActiveIndex = -1;
                slots[i].Sequence = 0;
            }

            const uint targetMetricId = 0x305D1556U;

            // Register metric directly in the registry table
            int assignedSlot = registry->RegisterOrGetSlot(targetMetricId);
            Assert.True(assignedSlot >= 0);

            slots[assignedSlot].BufferA = new MetricSnapshotFrame
            {
                MetricTypeId = targetMetricId,
                NodeId = 30,
                HighwayId = 0,
                TimestampNs = 1_700_000_000,
                PayloadSize = 24,
            };
            slots[assignedSlot].ActiveIndex = 0;
            slots[assignedSlot].Sequence = 2;

            bool found = DoubleBufferReader.TryReadMetric(
                slots,
                registry,
                targetMetricId,
                out var frame
            );
            Assert.True(found);
            Assert.Equal(targetMetricId, frame.MetricTypeId);
            Assert.Equal(30, frame.NodeId);
            Assert.Equal(1_700_000_000, frame.TimestampNs);

            bool notFound = DoubleBufferReader.TryReadMetric(slots, registry, 0xDEADBEEFU, out _);
            Assert.False(notFound);
        }
        finally
        {
            NativeMemory.Free(slab);
        }
    }

    [Fact]
    public void TryReadMetricLinear_FallbackScansAcrossActiveSlots()
    {
        const int slotCount = 8;
        var slots = (DoubleBufferedSlot*)
            NativeMemory.AllocZeroed((nuint)(slotCount * sizeof(DoubleBufferedSlot)));

        try
        {
            for (int i = 0; i < slotCount; i++)
            {
                slots[i].ActiveIndex = -1;
                slots[i].Sequence = 0;
            }

            const uint targetMetricId = 0x305D1556U;

            slots[3].BufferA = new MetricSnapshotFrame
            {
                MetricTypeId = targetMetricId,
                NodeId = 30,
                HighwayId = 0,
                TimestampNs = 1_700_000_000,
                PayloadSize = 24,
            };
            slots[3].ActiveIndex = 0;
            slots[3].Sequence = 2;

            bool found = DoubleBufferReader.TryReadMetricLinear(
                slots,
                slotCount,
                targetMetricId,
                out var frame
            );
            Assert.True(found);
            Assert.Equal(targetMetricId, frame.MetricTypeId);
            Assert.Equal(30, frame.NodeId);
            Assert.Equal(1_700_000_000, frame.TimestampNs);

            bool notFound = DoubleBufferReader.TryReadMetricLinear(
                slots,
                slotCount,
                0xDEADBEEFU,
                out _
            );
            Assert.False(notFound);
        }
        finally
        {
            NativeMemory.Free(slots);
        }
    }

    [Fact]
    public void GetActiveMetricTypeIds_NullOrEmptyInputs_ReturnsZero()
    {
        Span<uint> destination = stackalloc uint[16];
        var slot = (DoubleBufferedSlot*)NativeMemory.AllocZeroed((nuint)sizeof(DoubleBufferedSlot));

        try
        {
            Assert.Equal(0, DoubleBufferReader.GetActiveMetricTypeIds(null, 16, destination));
            Assert.Equal(0, DoubleBufferReader.GetActiveMetricTypeIds(slot, 0, destination));
            Assert.Equal(0, DoubleBufferReader.GetActiveMetricTypeIds(slot, -1, destination));
            Assert.Equal(0, DoubleBufferReader.GetActiveMetricTypeIds(slot, 16, Span<uint>.Empty));
        }
        finally
        {
            NativeMemory.Free(slot);
        }
    }

    [Fact]
    public void GetActiveMetricTypeIds_PopulatesOnlyInitializedSlotsWithTrue32BitTypeIds()
    {
        const int slotCount = 10;
        var slots = (DoubleBufferedSlot*)
            NativeMemory.AllocZeroed((nuint)(slotCount * sizeof(DoubleBufferedSlot)));

        try
        {
            for (int i = 0; i < slotCount; i++)
            {
                slots[i].ActiveIndex = -1;
                slots[i].Sequence = 0;
            }

            const uint idA = 0x0E12F5D5U;
            const uint idB = 0x305D1556U;
            const uint idC = 0xD0066128U;

            slots[2].BufferA = new MetricSnapshotFrame { MetricTypeId = idA, PayloadSize = 32 };
            slots[2].ActiveIndex = 0;
            slots[2].Sequence = 2;

            slots[5].BufferB = new MetricSnapshotFrame { MetricTypeId = idB, PayloadSize = 32 };
            slots[5].ActiveIndex = 1;
            slots[5].Sequence = 2;

            slots[8].BufferA = new MetricSnapshotFrame { MetricTypeId = idC, PayloadSize = 32 };
            slots[8].ActiveIndex = 0;
            slots[8].Sequence = 2;

            Span<uint> destination = stackalloc uint[slotCount];
            int written = DoubleBufferReader.GetActiveMetricTypeIds(slots, slotCount, destination);

            Assert.Equal(3, written);
            Assert.Equal(idA, destination[0]);
            Assert.Equal(idB, destination[1]);
            Assert.Equal(idC, destination[2]);
        }
        finally
        {
            NativeMemory.Free(slots);
        }
    }

    [Fact]
    public void GetActiveMetricTypeIds_DestinationBufferTooSmall_TruncatesCleanlyWithoutOverflow()
    {
        const int slotCount = 8;
        var slots = (DoubleBufferedSlot*)
            NativeMemory.AllocZeroed((nuint)(slotCount * sizeof(DoubleBufferedSlot)));

        try
        {
            for (int i = 0; i < slotCount; i++)
            {
                slots[i].BufferA = new MetricSnapshotFrame
                {
                    MetricTypeId = (uint)(0x1000 + i),
                    PayloadSize = 16,
                };
                slots[i].ActiveIndex = 0;
                slots[i].Sequence = 2;
            }

            Span<uint> destination = stackalloc uint[3];
            int written = DoubleBufferReader.GetActiveMetricTypeIds(slots, slotCount, destination);

            Assert.Equal(3, written);
            Assert.Equal(0x1000U, destination[0]);
            Assert.Equal(0x1001U, destination[1]);
            Assert.Equal(0x1002U, destination[2]);
        }
        finally
        {
            NativeMemory.Free(slots);
        }
    }

    [Fact]
    public void SweepBatch_PropagatesTrue32BitMetricTypeId_IntoMetricRecord()
    {
        const int slotCount = 4;
        var slots = (DoubleBufferedSlot*)
            NativeMemory.AllocZeroed((nuint)(slotCount * sizeof(DoubleBufferedSlot)));

        try
        {
            for (int i = 0; i < slotCount; i++)
            {
                slots[i].ActiveIndex = -1;
                slots[i].Sequence = 0;
            }

            const uint testMetricId = 0x305D1556U;

            slots[1].BufferA = new MetricSnapshotFrame
            {
                MetricTypeId = testMetricId,
                NodeId = 10,
                HighwayId = 2,
                TimestampNs = 999_999_999,
                PayloadSize = 24,
            };
            slots[1].ActiveIndex = 0;
            slots[1].Sequence = 2;

            Span<MetricRecord> destination = stackalloc MetricRecord[4];
            ushort cursor = 0;

            int written = DoubleBufferReader.SweepBatch(
                slots,
                slotCount,
                nodeId: 10,
                destination,
                ref cursor
            );

            Assert.Equal(1, written);
            Assert.Equal(testMetricId, destination[0].MetricTypeId);
            Assert.Equal(testMetricId, destination[0].Frame.MetricTypeId);
            Assert.Equal(10, destination[0].NodeId);
        }
        finally
        {
            NativeMemory.Free(slots);
        }
    }

    [Fact]
    public void TryRead_ConcurrentWriterFlipping_NeverProducesTornSnapshot()
    {
        const int iterations = 1_000_000;
        const long patternA = 0x5555555555555555L;
        const long patternB = 0x2AAAAAAAAAAAAAAAL;

        var slot = (DoubleBufferedSlot*)NativeMemory.AllocZeroed((nuint)sizeof(DoubleBufferedSlot));
        slot->ActiveIndex = -1;
        slot->Sequence = 0;

        using var cts = new CancellationTokenSource();
        var ct = cts.Token;
        Task? writerTask = null;

        try
        {
            // Simulated writer implementing the true Seqlock protocol used in LatestMetricStore
            writerTask = Task.Run(() =>
            {
                bool toggle = false;

                while (!ct.IsCancellationRequested)
                {
                    long pattern = toggle ? patternA : patternB;
                    byte highway = (byte)(toggle ? 1 : 2);
                    toggle = !toggle;

                    int active = Volatile.Read(ref slot->ActiveIndex);
                    int inactive = active == 0 ? 1 : 0;
                    int seq = Volatile.Read(ref slot->Sequence);

                    // 1. Mark Odd (writer actively mutating)
                    Volatile.Write(ref slot->Sequence, seq + 1);
                    Thread.MemoryBarrier();

                    // 2. Populate inactive buffer
                    if (inactive == 0)
                    {
                        slot->BufferA.TimestampNs = pattern;
                        slot->BufferA.HighwayId = highway;
                        slot->BufferA.MetricTypeId = 0x1000;
                    }
                    else
                    {
                        slot->BufferB.TimestampNs = pattern;
                        slot->BufferB.HighwayId = highway;
                        slot->BufferB.MetricTypeId = 0x2000;
                    }

                    // 3. Store-Store barrier
                    Thread.MemoryBarrier();

                    // 4. Publish active selector
                    Volatile.Write(ref slot->ActiveIndex, inactive);

                    // 5. Mark Even (quiescent publication complete)
                    Volatile.Write(ref slot->Sequence, seq + 2);
                }
            });

            // Spin until writer commits its first flip
            SpinWait.SpinUntil(() => Volatile.Read(ref slot->ActiveIndex) >= 0, 5000);

            for (int i = 0; i < iterations; i++)
            {
                if (DoubleBufferReader.TryRead(slot, out var frame))
                {
                    long ts = frame.TimestampNs;

                    if (ts == 0)
                        continue;

                    Assert.True(
                        ts == patternA || ts == patternB,
                        $"Torn read detected on iteration {i}! Unexpected timestamp: 0x{ts:X16}"
                    );

                    // Confirm entire frame remains in lockstep with the timestamp's generation
                    byte expectedHighway = ts == patternA ? (byte)1 : (byte)2;
                    Assert.Equal(expectedHighway, frame.HighwayId);
                }
            }
        }
        finally
        {
            // Cancel and await writer task completion before freeing off-heap memory
            cts.Cancel();
            if (writerTask != null)
            {
                try
                {
                    writerTask.Wait(TimeSpan.FromSeconds(5));
                }
                catch (AggregateException) { }
            }

            NativeMemory.Free(slot);
        }
    }
}
