using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Memory.Collections.CircularWindow;
using Observability.Core;
using Observability.Core.Egress;
using Observability.Core.Events;
using Observability.Core.Metrics;
using Observability.Core.Protocol;
using Observability.Reader.Engine;
using Observability.Runtime.Egress.Hosting;
using Observability.Runtime.Egress.SharedMemory;
using Platform.Memory.Shared;
using Xunit.Abstractions;

namespace Observability.Runtime.Egress.Tests;

public sealed unsafe class SharedMemoryStoreIntegrityTests(ITestOutputHelper output)
{
    [StructLayout(LayoutKind.Sequential, Pack = 8, Size = 32)]
    private struct TestCombatMetric
    {
        public ulong Sequence;
        public ulong ValueA;
        public ulong ValueB; // ValueA * 3
        public ulong Checksum; // ValueA ^ ValueB

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Update(ulong step)
        {
            Sequence = step;
            ValueA = step;
            ValueB = step * 3;
            Checksum = step ^ (step * 3);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly bool IsValid() => ValueB == (ValueA * 3) && Checksum == (ValueA ^ ValueB);
    }

    /// <summary>
    /// INVARIANT 1: Lock-Free Double-Buffering (Zero Torn Reads)
    /// External readers accessing the METR partition during sustained daemon ingestion
    /// observe strictly consistent snapshots via active buffer indexing and seqlock protection.
    /// </summary>
    [Fact]
    public void DoubleBuffering_PreventsTornReads_UnderHighContention()
    {
        const ushort targetMetricId = 0x0777;
        const int ringCapacity = 8192;
        const int poolCapacity = 65536;

        var options = EgressHostOptions.Default with
        {
            NodeId = 401,
            SegmentName = "test_integrity_torn_reads_shm",
            InboundPortCount = 1,
            InboundRingCapacity = ringCapacity,
            FlushIntervalMs = 2,
            TelemetryEventCapacity = 4096,
        };

        var bootstrapper = EgressBootstrapper.Boot(options: options);
        var sink = bootstrapper.AcquireIngestSink(portIndex: 0);

        // Resolve Metric Slab region directly out of the Host's SharedMemorySession (/dev/shm)
        SharedMemoryRegion metrRegion = bootstrapper.Host.Session.GetRegion(
            tag: SharedMemSegments.MetricSlab
        );
        byte* metrBase = metrRegion.Pointer;

        // In the embedded layout:
        // [0 .. 65,535] = MetricRegistry (64 KiB flat table)
        // [65,536 ..]   = DoubleBufferedSlot[4096] (768 KiB)
        var registry = MetricRegistry.Format(metrBase);
        var metricSlots = (DoubleBufferedSlot*)(metrBase + MetricSlabLayout.RegistryBytes);

        int batchBytes = ObservabilityBatchHeader.HeaderSize + sizeof(MetricSnapshotFrame);
        nuint totalPoolBytes = (nuint)(poolCapacity * batchBytes);
        byte* bufferPool = (byte*)
            NativeMemory.AlignedAlloc(byteCount: totalPoolBytes, alignment: 64);
        NativeMemory.Clear(ptr: bufferPool, byteCount: totalPoolBytes);

        for (int i = 0; i < poolCapacity; i++)
        {
            byte* b = bufferPool + (i * batchBytes);
            *(ObservabilityBatchHeader*)b = new ObservabilityBatchHeader(
                batchKind: ObservabilityKind.Metrics,
                itemCount: 1
            );
            var f = (MetricSnapshotFrame*)(b + ObservabilityBatchHeader.HeaderSize);
            f->MetricTypeId = targetMetricId;
            f->PayloadSize = (byte)sizeof(TestCombatMetric);
        }

        using var cts = new CancellationTokenSource();
        var token = cts.Token;

        using var startSignal = new ManualResetEventSlim(initialState: false);
        using var readySignal = new CountdownEvent(initialCount: 2);

        long totalReads = 0;
        long tornReads = 0;

        // 1. Dedicated OS Reader Thread (operating directly on SHM via DoubleBufferReader)
        var readerThread = new Thread(() =>
        {
            readySignal.Signal();
            startSignal.Wait();

            long localReads = 0;
            long localTorn = 0;

            while (!token.IsCancellationRequested)
            {
                if (
                    DoubleBufferReader.TryReadMetric(
                        slots: metricSlots,
                        registry: registry,
                        metricTypeId: targetMetricId,
                        frame: out MetricSnapshotFrame frame
                    )
                )
                {
                    localReads++;
                    var metric = (TestCombatMetric*)frame.GetPayloadPtr();
                    if (!metric->IsValid())
                    {
                        localTorn++;
                    }
                }
                else
                {
                    Thread.SpinWait(iterations: 5);
                }
            }

            Interlocked.Add(ref totalReads, localReads);
            Interlocked.Add(ref tornReads, localTorn);
        })
        {
            Name = "Integrity.MetricReader",
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
        };

        // 2. Dedicated OS Ingress Producer Thread
        var producerThread = new Thread(() =>
        {
            readySignal.Signal();
            startSignal.Wait();

            ulong step = 1;
            while (!token.IsCancellationRequested)
            {
                byte* currentBatch = bufferPool + ((step & (poolCapacity - 1)) * (ulong)batchBytes);
                var currentFrame = (MetricSnapshotFrame*)(
                    currentBatch + ObservabilityBatchHeader.HeaderSize
                );
                currentFrame->TimestampNs = Stopwatch.GetTimestamp();

                var data = (TestCombatMetric*)currentFrame->GetPayloadPtr();
                data->Update(step: step);

                while (
                    !sink.Enqueue(
                        wireBuffer: currentBatch,
                        length: batchBytes,
                        routeMask: EgressRouteMask.All
                    )
                )
                {
                    Thread.SpinWait(iterations: 10);
                }
                step++;
            }
        })
        {
            Name = "Integrity.MetricProducer",
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
        };

        try
        {
            readerThread.Start();
            producerThread.Start();

            // Ensure both threads are running and scheduled before starting the timer
            readySignal.Wait();
            cts.CancelAfter(TimeSpan.FromMilliseconds(2000));
            startSignal.Set();

            readerThread.Join();
            producerThread.Join();

            bootstrapper.Dispose();

            output.WriteLine($"Total Reads: {totalReads:N0} | Torn Reads: {tornReads}");
            Assert.True(totalReads > 0, "Consumer observed zero reads.");
            Assert.Equal(0, tornReads);
        }
        finally
        {
            NativeMemory.AlignedFree(ptr: bufferPool);
        }
    }

    /// <summary>
    /// INVARIANT 2: Circular Window Capacity Eviction
    /// The producer writes directly to the shared memory circular window,
    /// cleanly advancing the monotonic cursor and wrapping the index mask.
    /// </summary>
    [Fact]
    public void EventWindow_EvictsOldest_WhenCapacityReached()
    {
        const int capacity = 256;
        const int totalEventsProduced = 600;

        var options = EgressHostOptions.Default with
        {
            NodeId = 402,
            SegmentName = "test_integrity_eviction_shm",
            InboundPortCount = 1,
            InboundRingCapacity = 2048,
            FlushIntervalMs = 5,
            TelemetryEventCapacity = capacity,
        };

        var bootstrapper = EgressBootstrapper.Boot(options: options);
        var sink = bootstrapper.AcquireIngestSink(portIndex: 0);

        SharedMemoryRegion evntRegion = bootstrapper.Host.Session.GetRegion(
            tag: SharedMemSegments.EventWindow
        );
        var eventCursorPtr = (long*)evntRegion.Pointer;
        var eventSlots = (CircularWindowSlot<EventEnvelope>*)(evntRegion.Pointer + 64);

        int batchBytes = ObservabilityBatchHeader.HeaderSize + sizeof(EventEnvelope);
        byte* buffer = (byte*)
            NativeMemory.AlignedAlloc(byteCount: (nuint)batchBytes, alignment: 64);
        NativeMemory.Clear(ptr: buffer, byteCount: (nuint)batchBytes);

        *(ObservabilityBatchHeader*)buffer = new ObservabilityBatchHeader(
            batchKind: ObservabilityKind.Events,
            itemCount: 1
        );
        var envelope = (EventEnvelope*)(buffer + ObservabilityBatchHeader.HeaderSize);

        try
        {
            for (int i = 1; i <= totalEventsProduced; i++)
            {
                *envelope = new EventEnvelope(
                    timestampNs: i * 1000,
                    templateId: 0x01000001,
                    nodeId: options.NodeId,
                    highwayId: 1,
                    level: (byte)DiagnosticLevel.Info,
                    arg0: (ulong)i,
                    arg1: (ulong)(i * 2)
                );

                while (
                    !sink.Enqueue(
                        wireBuffer: buffer,
                        length: batchBytes,
                        routeMask: EgressRouteMask.All
                    )
                )
                {
                    Thread.SpinWait(iterations: 5);
                }
            }

            Thread.Sleep(millisecondsTimeout: 30);

            // Verify cursor advanced to exact total count
            long currentCursor = Volatile.Read(location: ref *eventCursorPtr);
            Assert.Equal(expected: totalEventsProduced, actual: currentCursor);

            // Verify physical slots contain the tail [345..600]
            ulong expectedMinSequence = totalEventsProduced - capacity + 1; // 345
            int mask = capacity - 1;

            for (long seq = currentCursor - capacity; seq < currentCursor; seq++)
            {
                EventEnvelope env = eventSlots[seq & mask].Value;
                Assert.True(
                    condition: env.Arg0 >= expectedMinSequence,
                    userMessage: $"Observed evicted sequence {env.Arg0}"
                );
            }

            bootstrapper.Dispose();
        }
        finally
        {
            NativeMemory.AlignedFree(ptr: buffer);
        }
    }
}
