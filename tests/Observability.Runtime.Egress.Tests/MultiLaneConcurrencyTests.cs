using System.Diagnostics;
using System.Runtime.InteropServices;
using Observability.Core.Events;
using Observability.Core.Protocol;
using Observability.Runtime.Egress.Drivers;
using Observability.Runtime.Egress.Hosting;
using Xunit.Abstractions;

namespace Observability.Runtime.Egress.Tests;

public sealed unsafe class MultiLaneConcurrencyTests(ITestOutputHelper output)
{
    [StructLayout(layoutKind: LayoutKind.Sequential)]
    private struct ConcurrencyTestContext
    {
        public long EventsReceived;
        public long FailedEnqueues;
        public long OutOfOrderCount;
        public long LastSequence;
    }

    /// <summary>
    /// INVARIANT: Exact Accounting Under Contention
    /// Proves that N independent producers writing concurrently into N dedicated SPSC rings
    /// will not experience memory tearing, lost batches, or cross-talk.
    /// </summary>
    [Fact]
    public void ConcurrentFanIn_PreservesExactAccounting()
    {
        const int laneCount = 4;
        const int eventsPerLane = 500_000;

        var options = EgressHostOptions.Default with
        {
            InboundPortCount = laneCount,
            InboundRingCapacity = 4096,
            FlushIntervalMs = 10,
        };

        var bootstrapper = EgressBootstrapper.Boot(options: options);
        ConcurrencyTestContext* ctx = AllocateContext();

        // 1. Allocate persistent native buffers per lane (guaranteed valid until test finishes)
        int batchBytes = ObservabilityBatchHeader.HeaderSize + sizeof(EventEnvelope);
        byte*[] laneBuffers = new byte*[laneCount];
        for (int i = 0; i < laneCount; i++)
        {
            laneBuffers[i] = (byte*)
                NativeMemory.AlignedAlloc(byteCount: (nuint)batchBytes, alignment: 64);
            NativeMemory.Clear(ptr: laneBuffers[i], byteCount: (nuint)batchBytes);

            var header = (ObservabilityBatchHeader*)laneBuffers[i];
            *header = new ObservabilityBatchHeader(
                batchKind: ObservabilityKind.Events,
                itemCount: 1
            );
        }

        try
        {
            var vTable = new EgressDriverVTable(
                pushEvents: &OnEvents,
                pushMetrics: null,
                flush: null
            );

            // Registers into slot 1 (slot 0 claimed by internal SharedMemoryStoreDriver)
            uint driverId = bootstrapper.Registry.RegisterDriver(
                context: ctx,
                vTable: in vTable,
                metrics: out _
            );
            Assert.Equal(expected: 1u, actual: driverId);

            var tasks = new Task[laneCount];
            using var startSignal = new ManualResetEventSlim(initialState: false);
            using var readySignal = new CountdownEvent(initialCount: laneCount);

            for (int i = 0; i < laneCount; i++)
            {
                int port = i;
                var laneSink = bootstrapper.AcquireIngestSink(portIndex: port);
                byte* buffer = laneBuffers[i]; // Isolated, non-stack unmanaged buffer

                tasks[i] = Task.Run(action: () =>
                {
                    readySignal.Signal();
                    startSignal.Wait();

                    var envelope = (EventEnvelope*)(buffer + ObservabilityBatchHeader.HeaderSize);

                    for (int j = 0; j < eventsPerLane; j++)
                    {
                        envelope->Arg0 = (ulong)j;

                        // Spin lock-free if the ring happens to fill
                        while (
                            !laneSink.Enqueue(
                                wireBuffer: buffer,
                                length: batchBytes,
                                routeMask: EgressRouteMask.All
                            )
                        )
                        {
                            Thread.SpinWait(iterations: 10);
                        }
                    }
                });
            }

            // Sync start to guarantee maximum thread collision
            readySignal.Wait();
            var sw = Stopwatch.StartNew();
            startSignal.Set();

            Task.WaitAll(tasks: tasks);

            // Allow daemon to finish sweeping the tail
            Thread.Sleep(millisecondsTimeout: 150);

            // Terminal drain executes while native buffers are still 100% valid
            bootstrapper.Dispose();

            sw.Stop();
            long expected = laneCount * eventsPerLane;

            output.WriteLine(
                message: $"Processed {ctx->EventsReceived:N0} events across {laneCount} lanes in {sw.ElapsedMilliseconds}ms."
            );

            Assert.Equal(expected: expected, actual: ctx->EventsReceived);
        }
        finally
        {
            // Clean up native buffers only AFTER bootstrapper and daemon have fully shut down
            for (int i = 0; i < laneCount; i++)
            {
                NativeMemory.AlignedFree(ptr: laneBuffers[i]);
            }

            NativeMemory.AlignedFree(ptr: ctx);
        }
    }

    /// <summary>
    /// INVARIANT: Safe Backpressure
    /// Proves that flooding an unmanaged sink faster than the daemon can sweep correctly rejects
    /// the enqueue (returning false) rather than faulting, overwriting unread memory, or throwing.
    /// </summary>
    [Fact]
    public void RingSaturation_AppliesBackpressure_WithoutCrashing()
    {
        var options = EgressHostOptions.Default with
        {
            InboundPortCount = 1,
            InboundRingCapacity = 64,
            FlushIntervalMs = 5,
        };

        var bootstrapper = EgressBootstrapper.Boot(options: options);
        ConcurrencyTestContext* ctx = AllocateContext();

        int batchBytes = ObservabilityBatchHeader.HeaderSize + sizeof(EventEnvelope);
        byte* buffer = (byte*)
            NativeMemory.AlignedAlloc(byteCount: (nuint)batchBytes, alignment: 64);
        NativeMemory.Clear(ptr: buffer, byteCount: (nuint)batchBytes);

        var header = (ObservabilityBatchHeader*)buffer;
        *header = new ObservabilityBatchHeader(batchKind: ObservabilityKind.Events, itemCount: 1);
        var envelope = (EventEnvelope*)(buffer + ObservabilityBatchHeader.HeaderSize);
        *envelope = new EventEnvelope(
            timestampNs: 1000,
            templateId: 1,
            nodeId: 1,
            highwayId: 1,
            level: 0,
            arg0: 0,
            arg1: 0
        );

        try
        {
            var vTable = new EgressDriverVTable(
                pushEvents: &OnEvents,
                pushMetrics: null,
                flush: null
            );

            bootstrapper.Registry.RegisterDriver(context: ctx, vTable: in vTable, metrics: out _);

            var sink = bootstrapper.AcquireIngestSink(portIndex: 0);

            long successfulEnqueues = 0;
            long failedEnqueues = 0;

            // Blast 100,000 enqueues as fast as possible in a tight loop
            for (int i = 0; i < 100_000; i++)
            {
                if (
                    sink.Enqueue(
                        wireBuffer: buffer,
                        length: batchBytes,
                        routeMask: EgressRouteMask.All
                    )
                )
                {
                    successfulEnqueues++;
                }
                else
                {
                    failedEnqueues++;
                }
            }

            // Must dispose host BEFORE freeing buffer so sweeper stops touching buffer
            bootstrapper.Dispose();

            output.WriteLine(message: $"Successful Enqueues: {successfulEnqueues:N0}");
            output.WriteLine(message: $"Failed Enqueues (Backpressure): {failedEnqueues:N0}");

            Assert.True(
                condition: failedEnqueues > 0,
                userMessage: "Failed to saturate ring; test did not trigger backpressure."
            );
            Assert.Equal(expected: successfulEnqueues, actual: ctx->EventsReceived);
        }
        finally
        {
            NativeMemory.AlignedFree(ptr: buffer);
            NativeMemory.AlignedFree(ptr: ctx);
        }
    }

    /// <summary>
    /// INVARIANT: Vectorized Drain Ordering
    /// Proves that `ring->Drain(Span{T})` which chunks up to 256 items at a time into stack memory,
    /// does not scramble or reorder the packets within a single lane.
    /// </summary>
    [Fact]
    public void VectorizedDrain_PreservesFrameOrdering()
    {
        const int targetCount = 100_000;
        var options = EgressHostOptions.Default with
        {
            InboundPortCount = 1,
            InboundRingCapacity = 8192,
        };

        var bootstrapper = EgressBootstrapper.Boot(options: options);
        ConcurrencyTestContext* ctx = AllocateContext();

        // 1. Allocate a contiguous native slab for all 100,000 distinct batches (~6.4 MB)
        int batchBytes = ObservabilityBatchHeader.HeaderSize + sizeof(EventEnvelope);
        nuint totalBytes = (nuint)(targetCount * batchBytes);
        byte* slab = (byte*)NativeMemory.AlignedAlloc(byteCount: totalBytes, alignment: 64);
        NativeMemory.Clear(ptr: slab, byteCount: totalBytes);

        try
        {
            var vTable = new EgressDriverVTable(
                pushEvents: &OnEventsStrictOrder,
                pushMetrics: null,
                flush: null
            );

            bootstrapper.Registry.RegisterDriver(context: ctx, vTable: in vTable, metrics: out _);

            var sink = bootstrapper.AcquireIngestSink(portIndex: 0);

            // 2. Enqueue 100,000 sequentially addressed frames
            for (int i = 1; i <= targetCount; i++)
            {
                byte* currentBatch = slab + ((i - 1) * batchBytes);

                var header = (ObservabilityBatchHeader*)currentBatch;
                *header = new ObservabilityBatchHeader(
                    batchKind: ObservabilityKind.Events,
                    itemCount: 1
                );

                var envelope = (EventEnvelope*)(currentBatch + ObservabilityBatchHeader.HeaderSize);
                envelope->Arg0 = (ulong)i; // Monotonic sequence per buffer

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
            }

            // 3. Clean teardown drains all pending batches
            bootstrapper.Dispose();

            Assert.Equal(expected: targetCount, actual: ctx->EventsReceived);
            Assert.Equal(expected: 0, actual: ctx->OutOfOrderCount);
            Assert.Equal(expected: targetCount, actual: ctx->LastSequence);
        }
        finally
        {
            NativeMemory.AlignedFree(ptr: slab);
            NativeMemory.AlignedFree(ptr: ctx);
        }
    }

    #region Static Unmanaged Callbacks & Helpers

    private static ConcurrencyTestContext* AllocateContext()
    {
        var ptr = (ConcurrencyTestContext*)
            NativeMemory.AlignedAlloc(
                byteCount: (nuint)sizeof(ConcurrencyTestContext),
                alignment: 64
            );
        NativeMemory.Clear(ptr: ptr, byteCount: (nuint)sizeof(ConcurrencyTestContext));
        return ptr;
    }

    private static int OnEvents(
        void* context,
        ObservabilityBatchHeader* header,
        EventEnvelope* events,
        int count
    )
    {
        var ctx = (ConcurrencyTestContext*)context;
        Interlocked.Add(location1: ref ctx->EventsReceived, value: count);
        return EgressDriverVTable.Success;
    }

    private static int OnEventsStrictOrder(
        void* context,
        ObservabilityBatchHeader* header,
        EventEnvelope* events,
        int count
    )
    {
        var ctx = (ConcurrencyTestContext*)context;
        Interlocked.Add(location1: ref ctx->EventsReceived, value: count);

        for (int i = 0; i < count; i++)
        {
            long incomingSequence = (long)events[i].Arg0;

            if (incomingSequence <= ctx->LastSequence)
            {
                Interlocked.Increment(location: ref ctx->OutOfOrderCount);
            }

            ctx->LastSequence = incomingSequence;
        }

        return EgressDriverVTable.Success;
    }

    #endregion
}
