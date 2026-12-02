using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core;
using Observability.Core.Egress;
using Observability.Core.Events;
using Observability.Core.Metrics;
using Observability.Core.Protocol;
using Observability.Reader.Engine;
using Observability.Runtime.Egress.Drivers;
using Observability.Runtime.Egress.Hosting;
using Observability.Runtime.Egress.SharedMemory;
using Platform.Memory.Shared;
using Xunit.Abstractions;

namespace Observability.Runtime.Egress.Tests;

public sealed unsafe class EgressChaosAndStressTests(ITestOutputHelper output)
{
    [StructLayout(LayoutKind.Sequential, Pack = 8, Size = 32)]
    private struct ChaosCombatMetric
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

    [StructLayout(LayoutKind.Sequential)]
    private struct ChaosDriverContext
    {
        public volatile int IsAlive;
        public long EventsReceived;
        public long MetricsReceived;
        public long CorruptedFrames;
    }

    // =========================================================================
    // CHAOS TEST 1: Dynamic Driver RCU Churn Under Full Saturating Ingress
    // =========================================================================

    [Fact]
    public void Chaos_DynamicDriverRegistrationAndUnregistration_UnderFullSaturatingLoad()
    {
        const int laneCount = 4;
        const int maxSlots = 32;
        const int testDurationMs = 2500;

        var options = EgressHostOptions.Default with
        {
            NodeId = 101,
            SegmentName = "test_chaos_rcu_shm",
            InboundPortCount = laneCount,
            InboundRingCapacity = 8192,
            MaxDriverSlots = maxSlots,
            FlushIntervalMs = 2,
            TelemetryEventCapacity = 16384,
        };

        var bootstrapper = EgressBootstrapper.Boot(options: options);

        // Pre-allocate 32 isolated unmanaged driver contexts
        nuint contextBytes = (nuint)(maxSlots * sizeof(ChaosDriverContext));
        ChaosDriverContext* contexts = (ChaosDriverContext*)
            NativeMemory.AlignedAlloc(byteCount: contextBytes, alignment: 64);
        NativeMemory.Clear(ptr: contexts, byteCount: contextBytes);

        // Pre-allocate independent wire buffers per lane
        const int poolPerLane = 8192;
        int batchBytes = ObservabilityBatchHeader.HeaderSize + sizeof(EventEnvelope);
        nuint totalPoolBytes = (nuint)(laneCount * poolPerLane * batchBytes);
        byte* laneBuffers = (byte*)
            NativeMemory.AlignedAlloc(byteCount: totalPoolBytes, alignment: 64);
        NativeMemory.Clear(ptr: laneBuffers, byteCount: totalPoolBytes);

        for (int l = 0; l < laneCount; l++)
        {
            for (int p = 0; p < poolPerLane; p++)
            {
                byte* b = laneBuffers + (((l * poolPerLane) + p) * batchBytes);
                var h = (ObservabilityBatchHeader*)b;
                *h = new ObservabilityBatchHeader(
                    batchKind: ObservabilityKind.Events,
                    itemCount: 1
                );
            }
        }

        using var cts = new CancellationTokenSource(
            delay: TimeSpan.FromMilliseconds(testDurationMs)
        );
        var token = cts.Token;

        using var startSignal = new ManualResetEventSlim(initialState: false);
        using var readySignal = new CountdownEvent(initialCount: laneCount + 1);

        long totalEnqueued = 0;
        long driverRegistrations = 0;
        long driverUnregistrations = 0;

        try
        {
            // 1. Ingestion producer threads
            var producerTasks = new Task[laneCount];
            for (int i = 0; i < laneCount; i++)
            {
                int port = i;
                var sink = bootstrapper.AcquireIngestSink(portIndex: port);
                byte* laneBase = laneBuffers + (port * poolPerLane * batchBytes);

                producerTasks[i] = Task.Run(() =>
                {
                    readySignal.Signal();
                    startSignal.Wait();

                    ulong seq = 1;
                    long localEnqueued = 0;

                    while (!token.IsCancellationRequested)
                    {
                        byte* curBuffer =
                            laneBase + ((seq & (poolPerLane - 1)) * (ulong)batchBytes);
                        var env = (EventEnvelope*)(curBuffer + ObservabilityBatchHeader.HeaderSize);
                        *env = new EventEnvelope(
                            timestampNs: Stopwatch.GetTimestamp(),
                            templateId: 0x01000001,
                            nodeId: (ushort)port,
                            highwayId: (byte)port,
                            level: (byte)DiagnosticLevel.Info,
                            arg0: seq,
                            arg1: seq * 3
                        );

                        if (
                            sink.Enqueue(
                                wireBuffer: curBuffer,
                                length: batchBytes,
                                routeMask: EgressRouteMask.All
                            )
                        )
                        {
                            localEnqueued++;
                        }
                        else
                        {
                            Thread.SpinWait(iterations: 10);
                        }

                        seq++;
                    }

                    Interlocked.Add(ref totalEnqueued, localEnqueued);
                });
            }

            // 2. Chaos Mutator Thread: Mutates dynamic driver slots [1..maxSlots-1] (Slot 0 is reserved for SharedMemStore)
            var chaosTask = Task.Run(() =>
            {
                readySignal.Signal();
                startSignal.Wait();

                var vTable = new EgressDriverVTable(
                    pushEvents: &OnChaosEvents,
                    pushMetrics: &OnChaosMetrics,
                    flush: null
                );
                var activeIds = stackalloc uint[maxSlots];
                for (int i = 0; i < maxSlots; i++)
                {
                    activeIds[i] = uint.MaxValue;
                }

                var rng = new Random(Seed: 42);

                while (!token.IsCancellationRequested)
                {
                    int action = rng.Next(0, 2);
                    int slot = rng.Next(1, maxSlots); // Strictly mutate dynamic slots [1..maxSlots - 1]

                    if (action == 0) // Register
                    {
                        if (activeIds[slot] == uint.MaxValue)
                        {
                            try
                            {
                                ChaosDriverContext* ctx = contexts + slot;
                                ctx->IsAlive = 1;
                                activeIds[slot] = bootstrapper.Registry.RegisterDriver(
                                    context: ctx,
                                    vTable: in vTable,
                                    metrics: out _
                                );
                                Interlocked.Increment(ref driverRegistrations);
                            }
                            catch (InvalidOperationException) { }
                        }
                    }
                    else // Unregister
                    {
                        if (activeIds[slot] != uint.MaxValue)
                        {
                            uint id = activeIds[slot];
                            activeIds[slot] = uint.MaxValue;

                            // RCU unregister: monotonic epoch progression guarantees dead slot bypass
                            bootstrapper.Registry.UnregisterDriver(driverId: id);
                            Volatile.Write(ref contexts[slot].IsAlive, 0);

                            Interlocked.Increment(ref driverUnregistrations);
                        }
                    }

                    Thread.SpinWait(rng.Next(20, 100));
                }
            });

            readySignal.Wait();
            startSignal.Set();

            Task.WaitAll(producerTasks);
            Task.WaitAll(chaosTask);

            bootstrapper.Dispose();

            output.WriteLine($"[Chaos] Total Enqueued: {totalEnqueued:N0}");
            output.WriteLine(
                $"[Chaos] Registrations: {driverRegistrations:N0} | Unregistrations: {driverUnregistrations:N0}"
            );

            for (int i = 0; i < maxSlots; i++)
            {
                Assert.Equal(0, contexts[i].CorruptedFrames);
            }
        }
        finally
        {
            NativeMemory.AlignedFree(laneBuffers);
            NativeMemory.AlignedFree(contexts);
        }
    }

    // =========================================================================
    // CHAOS TEST 2: Abrupt Host Disposal Under Full Saturation
    // =========================================================================

    [Fact]
    public void Chaos_AbruptDisposal_UnderMaximumIngestion_NeverDeadlocksOrCrashes()
    {
        const int laneCount = 4;
        const int ringCapacity = 2048;

        var options = EgressHostOptions.Default with
        {
            NodeId = 102,
            SegmentName = "test_chaos_disposal_shm",
            InboundPortCount = laneCount,
            InboundRingCapacity = 8192,
            FlushIntervalMs = 5,
            TelemetryEventCapacity = 16384,
        };

        var bootstrapper = EgressBootstrapper.Boot(options: options);

        int batchBytes = ObservabilityBatchHeader.HeaderSize + sizeof(EventEnvelope);
        nuint poolBytes = (nuint)(laneCount * ringCapacity * batchBytes);
        byte* slab = (byte*)NativeMemory.AlignedAlloc(byteCount: poolBytes, alignment: 64);
        NativeMemory.Clear(ptr: slab, byteCount: poolBytes);

        using var cts = new CancellationTokenSource();
        var token = cts.Token;

        using var startSignal = new ManualResetEventSlim(initialState: false);
        using var readySignal = new CountdownEvent(initialCount: laneCount);

        var tasks = new Task[laneCount];

        for (int i = 0; i < laneCount; i++)
        {
            int port = i;
            var sink = bootstrapper.AcquireIngestSink(portIndex: port);
            byte* laneBase = slab + (port * ringCapacity * batchBytes);

            tasks[i] = Task.Run(() =>
            {
                readySignal.Signal();
                startSignal.Wait();

                ulong step = 1;
                while (!token.IsCancellationRequested)
                {
                    byte* buffer = laneBase + ((step & (ringCapacity - 1)) * (ulong)batchBytes);
                    *(ObservabilityBatchHeader*)buffer = new ObservabilityBatchHeader(
                        batchKind: ObservabilityKind.Events,
                        itemCount: 1
                    );

                    var env = (EventEnvelope*)(buffer + ObservabilityBatchHeader.HeaderSize);
                    *env = new EventEnvelope(
                        timestampNs: (long)step,
                        templateId: 1,
                        nodeId: (ushort)port,
                        highwayId: (byte)port,
                        level: 0,
                        arg0: step,
                        arg1: 0
                    );

                    sink.Enqueue(
                        wireBuffer: buffer,
                        length: batchBytes,
                        routeMask: EgressRouteMask.All
                    );
                    step++;
                }
            });
        }

        try
        {
            readySignal.Wait();
            startSignal.Set();

            Thread.Sleep(150);

            cts.Cancel();
            Task.WaitAll(tasks);

            var sw = Stopwatch.StartNew();
            bootstrapper.Dispose();
            sw.Stop();

            output.WriteLine($"Abrupt teardown completed in {sw.ElapsedMilliseconds}ms.");

            Assert.True(sw.ElapsedMilliseconds < 3000, "Disposal hung under load.");
            Assert.False(bootstrapper.IsRunning, "Daemon reported running after disposal.");
        }
        finally
        {
            NativeMemory.AlignedFree(slab);
        }
    }

    // =========================================================================
    // EXTREME LOAD TEST 1: Zero GC Allocations on Hot Path
    // =========================================================================

    [Fact]
    public void ExtremeLoad_ZeroGCAllocations_UnderSustainedHighThroughput()
    {
        const int laneCount = 4;
        const int batchesPerLane = 1_000_000;

        var options = EgressHostOptions.Default with
        {
            NodeId = 103,
            SegmentName = "test_extreme_load_gc_shm",
            InboundPortCount = laneCount,
            InboundRingCapacity = 8192,
            FlushIntervalMs = 5,
            TelemetryEventCapacity = 16384,
        };

        var bootstrapper = EgressBootstrapper.Boot(options: options);

        var ctx = (ChaosDriverContext*)
            NativeMemory.AlignedAlloc(byteCount: (nuint)sizeof(ChaosDriverContext), alignment: 64);
        NativeMemory.Clear(ptr: ctx, byteCount: (nuint)sizeof(ChaosDriverContext));

        var vTable = new EgressDriverVTable(
            pushEvents: &OnChaosEvents,
            pushMetrics: null,
            flush: null
        );
        bootstrapper.Registry.RegisterDriver(context: ctx, vTable: in vTable, metrics: out _);

        const int ringSlab = 8192;
        int batchBytes = ObservabilityBatchHeader.HeaderSize + sizeof(EventEnvelope);
        nuint slabBytes = (nuint)(laneCount * ringSlab * batchBytes);
        byte* memoryPool = (byte*)NativeMemory.AlignedAlloc(byteCount: slabBytes, alignment: 64);
        NativeMemory.Clear(ptr: memoryPool, byteCount: slabBytes);

        for (int l = 0; l < laneCount; l++)
        {
            for (int b = 0; b < ringSlab; b++)
            {
                byte* ptr = memoryPool + (((l * ringSlab) + b) * batchBytes);
                *(ObservabilityBatchHeader*)ptr = new ObservabilityBatchHeader(
                    batchKind: ObservabilityKind.Events,
                    itemCount: 1
                );
                var env = (EventEnvelope*)(ptr + ObservabilityBatchHeader.HeaderSize);
                *env = new EventEnvelope(
                    timestampNs: 1000,
                    templateId: 1,
                    nodeId: (ushort)l,
                    highwayId: (byte)l,
                    level: 0,
                    arg0: (ulong)b,
                    arg1: 0
                );
            }
        }

        try
        {
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);

            int gen0Before = GC.CollectionCount(0);
            int gen1Before = GC.CollectionCount(1);
            int gen2Before = GC.CollectionCount(2);
            long bytesAllocatedBefore = GC.GetTotalAllocatedBytes(precise: true);

            var tasks = new Task[laneCount];
            using var startSignal = new ManualResetEventSlim(initialState: false);
            using var readySignal = new CountdownEvent(initialCount: laneCount);

            for (int i = 0; i < laneCount; i++)
            {
                int port = i;
                var sink = bootstrapper.AcquireIngestSink(portIndex: port);
                byte* laneBase = memoryPool + (port * ringSlab * batchBytes);

                tasks[i] = Task.Run(() =>
                {
                    readySignal.Signal();
                    startSignal.Wait();

                    for (int j = 0; j < batchesPerLane; j++)
                    {
                        byte* b = laneBase + ((j & (ringSlab - 1)) * batchBytes);
                        while (
                            !sink.Enqueue(
                                wireBuffer: b,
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

            readySignal.Wait();
            var sw = Stopwatch.StartNew();
            startSignal.Set();

            Task.WaitAll(tasks);
            Thread.Sleep(150);
            bootstrapper.Dispose();
            sw.Stop();

            long bytesAllocatedAfter = GC.GetTotalAllocatedBytes(precise: true);
            int gen0After = GC.CollectionCount(0);
            int gen1After = GC.CollectionCount(1);
            int gen2After = GC.CollectionCount(2);

            long totalBatches = laneCount * (long)batchesPerLane;
            double seconds = sw.Elapsed.TotalSeconds;
            double throughputMps = (totalBatches / seconds) / 1_000_000.0;

            output.WriteLine(
                $"[Performance] Processed {totalBatches:N0} batches in {sw.ElapsedMilliseconds}ms ({throughputMps:F2} M ops/sec)"
            );
            output.WriteLine(
                $"[GC Delta] Gen 0: {gen0After - gen0Before} | Gen 1: {gen1After - gen1Before} | Gen 2: {gen2After - gen2Before}"
            );
            output.WriteLine(
                $"[Heap Delta] Total bytes allocated during run: {bytesAllocatedAfter - bytesAllocatedBefore:N0} bytes"
            );

            Assert.Equal(totalBatches, ctx->EventsReceived);
            Assert.Equal(gen0Before, gen0After);
            Assert.Equal(gen1Before, gen1After);
            Assert.Equal(gen2Before, gen2After);
        }
        finally
        {
            NativeMemory.AlignedFree(memoryPool);
            NativeMemory.AlignedFree(ctx);
        }
    }

    // =========================================================================
    // EXTREME LOAD TEST 2: Shared Memory Reader Storm Under Saturating Ingress
    // =========================================================================

    [Fact]
    public void ExtremeLoad_SharedMemory_ConcurrentReaderStorm_UnderSaturatingIngress()
    {
        const int producerLanes = 4;
        const int readerThreads = 4;
        const int ringCapacity = 8192;
        const int poolCapacity = 32768;
        const ushort baseMetricId = 0x0100;

        var options = EgressHostOptions.Default with
        {
            NodeId = 104,
            SegmentName = "test_reader_storm_shm",
            InboundPortCount = producerLanes,
            InboundRingCapacity = ringCapacity,
            FlushIntervalMs = 2,
            TelemetryEventCapacity = 16384,
        };

        var bootstrapper = EgressBootstrapper.Boot(options: options);

        // Resolve Metric Slab region directly out of the Host's SharedMemorySession (/dev/shm)
        SharedMemoryRegion metricRegion = bootstrapper.Host.Session.GetRegion(
            SharedMemSegments.MetricSlab
        );
        byte* metrBase = metricRegion.Pointer;

        // In the updated embedded layout:
        // [0 .. 65,535] = MetricRegistry (64 KiB flat table)
        // [65,536 ..]   = DoubleBufferedSlot[4096] (768 KiB)
        var registry = MetricRegistry.Format(metrBase);
        var metricSlots = (DoubleBufferedSlot*)(metrBase + MetricSlabLayout.RegistryBytes);

        int batchBytes = ObservabilityBatchHeader.HeaderSize + sizeof(MetricSnapshotFrame);
        nuint poolBytes = (nuint)(producerLanes * poolCapacity * batchBytes);
        byte* metricPool = (byte*)NativeMemory.AlignedAlloc(byteCount: poolBytes, alignment: 64);
        NativeMemory.Clear(ptr: metricPool, byteCount: poolBytes);

        for (int l = 0; l < producerLanes; l++)
        {
            for (int p = 0; p < poolCapacity; p++)
            {
                byte* b = metricPool + (((l * poolCapacity) + p) * batchBytes);
                var h = (ObservabilityBatchHeader*)b;
                *h = new ObservabilityBatchHeader(
                    batchKind: ObservabilityKind.Metrics,
                    itemCount: 1
                );
                var f = (MetricSnapshotFrame*)(b + ObservabilityBatchHeader.HeaderSize);
                f->MetricTypeId = (ushort)(baseMetricId + l);
                f->PayloadSize = (byte)sizeof(ChaosCombatMetric);
            }
        }

        using var cts = new CancellationTokenSource();
        var token = cts.Token;

        using var startSignal = new ManualResetEventSlim(initialState: false);
        using var readySignal = new CountdownEvent(initialCount: producerLanes + readerThreads);

        long totalReads = 0;
        long tornReads = 0;
        long totalWrites = 0;

        var workerThreads = new Thread[producerLanes + readerThreads];

        try
        {
            // 1. Dedicated Out-of-Band OS Reader Threads (Operating directly on the SHM pointers via DoubleBufferReader)
            for (int r = 0; r < readerThreads; r++)
            {
                workerThreads[r] = new Thread(() =>
                {
                    readySignal.Signal();
                    startSignal.Wait();

                    long localReads = 0;
                    long localTorn = 0;
                    ulong attempts = 0;

                    while (!token.IsCancellationRequested)
                    {
                        uint targetId = (uint)(baseMetricId + (attempts++ % producerLanes));

                        if (
                            DoubleBufferReader.TryReadMetric(
                                slots: metricSlots,
                                registry: registry,
                                metricTypeId: targetId,
                                frame: out MetricSnapshotFrame frame
                            )
                        )
                        {
                            localReads++;
                            var metric = (ChaosCombatMetric*)frame.GetPayloadPtr();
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
                    IsBackground = true,
                    Priority = ThreadPriority.AboveNormal,
                };
                workerThreads[r].Start();
            }

            // 2. Dedicated OS Ingress Producer Threads
            for (int p = 0; p < producerLanes; p++)
            {
                int lane = p;
                var sink = bootstrapper.AcquireIngestSink(portIndex: lane);
                byte* laneBase = metricPool + (lane * poolCapacity * batchBytes);

                workerThreads[readerThreads + p] = new Thread(() =>
                {
                    readySignal.Signal();
                    startSignal.Wait();

                    ulong step = 1;
                    long localWrites = 0;

                    while (!token.IsCancellationRequested)
                    {
                        byte* currentBuffer =
                            laneBase + ((step & (poolCapacity - 1)) * (ulong)batchBytes);
                        var frame = (MetricSnapshotFrame*)(
                            currentBuffer + ObservabilityBatchHeader.HeaderSize
                        );
                        frame->TimestampNs = Stopwatch.GetTimestamp();

                        var metric = (ChaosCombatMetric*)frame->GetPayloadPtr();
                        metric->Update(step);

                        if (
                            sink.Enqueue(
                                wireBuffer: currentBuffer,
                                length: batchBytes,
                                routeMask: EgressRouteMask.All
                            )
                        )
                        {
                            localWrites++;
                        }
                        else
                        {
                            Thread.SpinWait(iterations: 10);
                        }

                        step++;
                    }

                    Interlocked.Add(ref totalWrites, localWrites);
                })
                {
                    IsBackground = true,
                    Priority = ThreadPriority.AboveNormal,
                };
                workerThreads[readerThreads + p].Start();
            }

            readySignal.Wait();
            cts.CancelAfter(2500);
            startSignal.Set();

            for (int i = 0; i < workerThreads.Length; i++)
            {
                workerThreads[i].Join();
            }

            bootstrapper.Dispose();

            output.WriteLine(
                $"[Storm] Writes: {totalWrites:N0} | Total Reads: {totalReads:N0} | Torn Reads: {tornReads}"
            );

            Assert.True(
                totalReads > 100_000,
                $"Reader storm did not achieve sufficient read volume (actual: {totalReads})."
            );
            Assert.Equal(0, tornReads);
        }
        finally
        {
            NativeMemory.AlignedFree(metricPool);
        }
    }

    #region Unmanaged Static Callbacks

    private static int OnChaosEvents(
        void* context,
        ObservabilityBatchHeader* header,
        EventEnvelope* envelopes,
        int count
    )
    {
        var ctx = (ChaosDriverContext*)context;
        if (ctx == null)
            return EgressDriverVTable.Success;

        Interlocked.Add(ref ctx->EventsReceived, count);
        return EgressDriverVTable.Success;
    }

    private static int OnChaosMetrics(
        void* context,
        ObservabilityBatchHeader* header,
        MetricSnapshotFrame* frames,
        int count
    )
    {
        var ctx = (ChaosDriverContext*)context;
        if (ctx == null)
            return EgressDriverVTable.Success;

        Interlocked.Add(ref ctx->MetricsReceived, count);

        for (int i = 0; i < count; i++)
        {
            var metric = (ChaosCombatMetric*)frames[i].GetPayloadPtr();
            if (!metric->IsValid())
            {
                Interlocked.Increment(ref ctx->CorruptedFrames);
            }
        }

        return EgressDriverVTable.Success;
    }

    #endregion
}
