using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core.Metrics;
using Observability.Probe.Primitives.Metric;

namespace Observability.Runtime.Probe.Tests;

[CollectionDefinition("NonParallelStress", DisableParallelization = true)]
public class NonParallelStressCollectionDefinition { }

[Collection("NonParallelStress")]
public sealed class SeqlockConcurrencyTests
{
    [StructLayout(LayoutKind.Sequential, Pack = 8, Size = 64)]
    private struct TestPayload64
    {
        public ulong ValueA;
        public ulong ValueB; // Invariant: ValueA * 2
        public ulong ValueC; // Invariant: ValueA * 3
        public ulong ValueD; // Invariant: ValueA * 4
        public ulong SequenceCheck;
        public unsafe fixed byte Padding[24];

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Set(ulong a)
        {
            ValueA = a;
            ValueB = a * 2;
            ValueC = a * 3;
            ValueD = a * 4;
            SequenceCheck = a ^ 0xDEADBEEFCAFEBABEU;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly bool Verify()
        {
            return ValueB == ValueA * 2
                && ValueC == ValueA * 3
                && ValueD == ValueA * 4
                && SequenceCheck == (ValueA ^ 0xDEADBEEFCAFEBABEU);
        }
    }

    [Fact]
    public unsafe void OpenWrite_MaintainsOddEvenSequenceTransitions()
    {
        IntPtr memory = AllocSlot();
        try
        {
            var slot = (MetricSnapshotSlot*)memory;
            MetricSnapshotSlot.Initialize<TestPayload64>(
                slot,
                metricTypeId: 10,
                nodeId: 1,
                highwayId: 0
            );

            // Initial active sequence starts at 2 (even, non-zero initialized state)
            Assert.Equal(2u, slot->Sequence);

            using (var scope = slot->OpenWrite<TestPayload64>(Stopwatch.GetTimestamp()))
            {
                // Must be odd during open write scope (transitions 2 -> 3)
                Assert.Equal(1u, slot->Sequence & 1);
                Assert.Equal(3u, slot->Sequence);
                scope.Value.Set(100);
            }

            // Must revert to even upon scope disposal (transitions 3 -> 4)
            Assert.Equal(0u, slot->Sequence & 1);
            Assert.Equal(4u, slot->Sequence);
        }
        finally
        {
            FreeSlot(memory);
        }
    }

    [Fact]
    public unsafe void BeginRead_WhenWriterActive_ReturnsOddSequence()
    {
        IntPtr memory = AllocSlot();
        try
        {
            var slot = (MetricSnapshotSlot*)memory;
            MetricSnapshotSlot.Initialize<TestPayload64>(
                slot,
                metricTypeId: 10,
                nodeId: 1,
                highwayId: 0
            );

            slot->Sequence = 5; // Manually simulate active writer

            uint seq = slot->BeginRead();
            Assert.Equal(1u, seq & 1);

            // Revert
            slot->Sequence = 6;
            seq = slot->BeginRead();
            Assert.Equal(0u, seq & 1);
            Assert.True(slot->ValidateRead(seq));
        }
        finally
        {
            FreeSlot(memory);
        }
    }

    [Fact]
    public unsafe void PayloadWrite_DoesNotCorruptControlPlaneHeader()
    {
        IntPtr memory = AllocSlot();
        try
        {
            var slot = (MetricSnapshotSlot*)memory;
            MetricSnapshotSlot.Initialize<TestPayload64>(
                slot,
                metricTypeId: 0xBEEF,
                nodeId: 0xCAFE,
                highwayId: 7
            );

            var payload = new TestPayload64();
            payload.Set(123456789);

            slot->Write(in payload, 999999999);

            // Assert Cache Line 0 metadata untouched
            Assert.Equal((ushort)0xBEEF, slot->MetricTypeId);
            Assert.Equal((ushort)0xCAFE, slot->NodeId);
            Assert.Equal((byte)7, slot->HighwayId);
            Assert.Equal((ushort)sizeof(TestPayload64), slot->PayloadSize);
            Assert.Equal(999999999, slot->LastUpdatedNs);
        }
        finally
        {
            FreeSlot(memory);
        }
    }

    [Fact]
    public async Task SingleWriter_MultiReader_NoTornReadsUnderHighContention()
    {
        const int readerCount = 4;
        IntPtr slotMemory = AllocSlot();

        try
        {
            InitializeSlot(slotMemory, 101, 1, 0);

            // Pre-seed iteration 0 so readers spawned before writer loop starts see valid invariants
            WritePayload(slotMemory, 0);

            using var writerCts = new CancellationTokenSource();
            using var readerCts = new CancellationTokenSource();

            int tornReadsDetected = 0;
            long successfulReads = 0;
            long failedReads = 0;
            long totalWrites = 0;

            // 1. Writer Task: Writes continuously until writerCts is cancelled
            Task writerTask = Task.Run(() =>
            {
                ulong iteration = 1;
                while (!writerCts.IsCancellationRequested)
                {
                    WritePayload(slotMemory, iteration);
                    iteration++;
                    Thread.SpinWait(40);
                }
                Interlocked.Exchange(ref totalWrites, (long)iteration);
            });

            // 2. Reader Tasks: Read continuously until readerCts is cancelled
            var readers = new Task[readerCount];
            for (int i = 0; i < readerCount; i++)
            {
                readers[i] = Task.Run(() =>
                {
                    long localSuccess = 0;
                    long localFailed = 0;

                    while (!readerCts.IsCancellationRequested)
                    {
                        if (TryReadPayload(slotMemory, out TestPayload64 snapshot, maxRetries: 64))
                        {
                            if (!snapshot.Verify())
                            {
                                Interlocked.Increment(ref tornReadsDetected);
                            }
                            localSuccess++;
                        }
                        else
                        {
                            localFailed++;
                        }
                    }

                    Interlocked.Add(ref successfulReads, localSuccess);
                    Interlocked.Add(ref failedReads, localFailed);
                });
            }

            // Run under contention for 750ms
            await Task.Delay(750);

            // -------------------------------------------------------------
            // Phased Teardown
            // -------------------------------------------------------------
            // Step 1: Stop Writer first
            await writerCts.CancelAsync();
            await writerTask;

            // Step 2: Stop Readers
            await readerCts.CancelAsync();
            await Task.WhenAll(readers);

            // -------------------------------------------------------------
            // Assertions
            // -------------------------------------------------------------
            Assert.Equal(0, tornReadsDetected);
            Assert.True(successfulReads > 0, "No successful reads executed.");
            Assert.True(Volatile.Read(ref totalWrites) > 0, "No writes executed.");
        }
        finally
        {
            FreeSlot(slotMemory);
        }
    }

    private static unsafe IntPtr AllocSlot()
    {
        return (IntPtr)NativeMemory.AlignedAlloc(MetricSnapshotSlot.SlotSize, 64);
    }

    private static unsafe void FreeSlot(IntPtr handle)
    {
        NativeMemory.AlignedFree((void*)handle);
    }

    private static unsafe void InitializeSlot(
        IntPtr handle,
        ushort typeId,
        ushort nodeId,
        byte highwayId
    )
    {
        var slot = (MetricSnapshotSlot*)handle;
        NativeMemory.Clear(slot, MetricSnapshotSlot.SlotSize);
        MetricSnapshotSlot.Initialize<TestPayload64>(slot, typeId, nodeId, highwayId);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe void WritePayload(IntPtr handle, ulong value)
    {
        var slot = (MetricSnapshotSlot*)handle;
        using var scope = slot->OpenWrite<TestPayload64>(Stopwatch.GetTimestamp());
        scope.Value.Set(value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe bool TryReadPayload(
        IntPtr handle,
        out TestPayload64 payload,
        int maxRetries
    )
    {
        var slot = (MetricSnapshotSlot*)handle;
        return slot->TryRead(out payload, maxRetries);
    }
}
