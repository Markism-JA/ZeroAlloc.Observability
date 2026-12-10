using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core;
using Observability.Core.Egress;
using Observability.Core.Events;
using Observability.Core.Protocol;
using Observability.Drivers.Egress.ClickHouse;
using Observability.Egress.ClickHouse.Generated;
using Observability.Runtime.Egress.Hosting;
using Observability.Runtime.Egress.MacroHarness.Metrics;
using Observability.Runtime.Egress.MacroHarness.Native;
using Platform.Memory;

namespace Observability.Runtime.Egress.MacroHarness.Probes;

public enum ClickHouseStressMode
{
    SaturatedPush,
    PacedTransit,
}

public static unsafe class ClickHouseStressProbe
{
    private const string _segmentPrefix = "macro_ch_shm";
    private const ushort _nodeId = 10;
    private const int _inboundCapacity = 65_536;
    private const int _windowCapacity = 131_072;

    public static void Run(
        string clickHouseHost = "127.0.0.1",
        int clickHousePort = 8123,
        ClickHouseStressMode mode = ClickHouseStressMode.SaturatedPush,
        int targetOpsPerSec = 2_000_000,
        int producerCpu = 0,
        int daemonCpu = 1,
        int networkWorkerCpu = 2,
        int durationMs = 5000
    )
    {
        Console.WriteLine("\n==================================================================");
        Console.WriteLine(
            $" [PROBE] ClickHouse Max-Limit Egress: C{producerCpu} -> C{daemonCpu} -> C{networkWorkerCpu} -> CH"
        );
        Console.WriteLine(
            $" Mode: {mode} | Target: {(mode == ClickHouseStressMode.PacedTransit ? $"{targetOpsPerSec:N0} ops/s" : "MAX SATURATION")}"
        );
        Console.WriteLine(
            $" Target ClickHouse: http://{clickHouseHost}:{clickHousePort} (Duration: {durationMs:N0} ms)"
        );
        Console.WriteLine("==================================================================");

        string shmName = $"{_segmentPrefix}_{_nodeId}";
        NativeMemoryMap.UnlinkShared(shmName);

        var hostOpts = EgressHostOptions.Default with
        {
            NodeId = _nodeId,
            SegmentName = shmName,
            InboundPortCount = 1,
            InboundRingCapacity = _inboundCapacity,
            TelemetryEventCapacity = _windowCapacity,
            FlushIntervalMs = 0,
        };

        var chOpts = ClickHouseDriverOptions.Default with
        {
            TransportType = ClickHouseTransportType.Tcp,
            Host = clickHouseHost,
            Port = clickHousePort,
            SocketBufferSize = 4 * 1024 * 1024,
            QueueCapacity = 32_768,
            SlabCapacityBytes = 2 * 1024 * 1024,
            FlushThresholdBytes = 1 * 1024 * 1024,
            FlushTimeoutMs = 10,
            AsyncInsert = true,
            WaitForAsyncInsert = false,
        };

        EgressBootstrapper? bootstrapper = null;
        ClickHouseStoreDriver? chDriver = null;

        const int poolSize = _inboundCapacity;
        int batchBytes = ObservabilityBatchHeader.HeaderSize + sizeof(EventEnvelope);
        byte* pool = (byte*)NativeMemory.AlignedAlloc((nuint)(poolSize * batchBytes), 64);
        NativeMemory.Clear(pool, (nuint)(poolSize * batchBytes));

        try
        {
            // 1. Boot host and sweeper pipeline first
            bootstrapper = EgressBootstrapper.Boot(hostOpts);

            // 2. Instantiate ClickHouse driver
            chDriver = new ClickHouseStoreDriver(chOpts, &ClickHouseMetricManifest.PopulateTable);

            // 3. Register into an active registry (late-start spawns worker loop automatically)
            uint chSlot = chDriver.Register(bootstrapper.Registry);
            ulong chRouteMask = 1UL << (int)chSlot;

            var sink = bootstrapper.AcquireIngestSink(0);
            var histogram = new LatencyHistogram();

            int running = 1;
            long totalProduced = 0;
            long producerDrops = 0;

            using var readyGate = new ManualResetEventSlim(false);
            using var startGate = new ManualResetEventSlim(false);

            var producerThread = new Thread(() =>
            {
                LinuxAffinity.PinCurrentThread(producerCpu);
                readyGate.Set();
                startGate.Wait();

                long intervalTicks =
                    targetOpsPerSec > 0 ? (long)(Stopwatch.Frequency / (double)targetOpsPerSec) : 0;

                long nextScheduledTick = Stopwatch.GetTimestamp();
                double ticksToNs = 1_000_000_000.0 / Stopwatch.Frequency;
                ulong seq = 1;

                if (mode == ClickHouseStressMode.SaturatedPush)
                {
                    while (Volatile.Read(ref running) != 0)
                    {
                        byte* cur = pool + ((seq & (poolSize - 1)) * (ulong)batchBytes);
                        *(ObservabilityBatchHeader*)cur = new ObservabilityBatchHeader(
                            ObservabilityKind.Events,
                            itemCount: 1
                        );

                        var env = (EventEnvelope*)(cur + ObservabilityBatchHeader.HeaderSize);
                        long startTick = Stopwatch.GetTimestamp();

                        *env = new EventEnvelope(
                            timestampNs: startTick,
                            templateId: 100,
                            nodeId: _nodeId,
                            highwayId: 1,
                            level: (byte)DiagnosticLevel.Info,
                            arg0: seq,
                            arg1: 0
                        );

                        if (sink.Enqueue(cur, batchBytes, chRouteMask))
                        {
                            totalProduced++;
                            seq++;
                        }
                        else
                        {
                            producerDrops++;
                            Thread.SpinWait(4);
                        }
                    }
                }
                else
                {
                    while (Volatile.Read(ref running) != 0)
                    {
                        while (Stopwatch.GetTimestamp() < nextScheduledTick)
                        {
                            Thread.SpinWait(2);
                        }

                        byte* cur = pool + ((seq & (poolSize - 1)) * (ulong)batchBytes);
                        *(ObservabilityBatchHeader*)cur = new ObservabilityBatchHeader(
                            ObservabilityKind.Events,
                            itemCount: 1
                        );

                        var env = (EventEnvelope*)(cur + ObservabilityBatchHeader.HeaderSize);
                        long startTick = Stopwatch.GetTimestamp();

                        *env = new EventEnvelope(
                            timestampNs: startTick,
                            templateId: 100,
                            nodeId: _nodeId,
                            highwayId: 1,
                            level: (byte)DiagnosticLevel.Info,
                            arg0: seq,
                            arg1: 0
                        );

                        if (sink.Enqueue(cur, batchBytes, chRouteMask))
                        {
                            totalProduced++;
                            seq++;
                            long elapsedNs = (long)(
                                (Stopwatch.GetTimestamp() - startTick) * ticksToNs
                            );
                            histogram.Record(elapsedNs);
                        }
                        else
                        {
                            producerDrops++;
                        }

                        nextScheduledTick += intervalTicks;
                    }
                }
            })
            {
                IsBackground = true,
                Priority = ThreadPriority.Highest,
                Name = "Stress-Producer",
            };

            producerThread.Start();
            readyGate.Wait();
            startGate.Set();

            var sw = Stopwatch.StartNew();
            Thread.Sleep(durationMs);
            Volatile.Write(ref running, 0);

            producerThread.Join();
            sw.Stop();

            Console.WriteLine(
                "\n[DRAIN] Shutting down daemon pipeline and draining socket worker..."
            );

            // Phase 1: Stop the host pipeline.
            // Rejects ingress, drains SPSC rings, seals partition slabs, and joins the worker thread.
            bootstrapper.Stop();

            // Phase 2: Safely snapshot metrics while the memory slab is intact and writers are stopped.
            EgressDriverMetrics metricsSnapshot = ReadSeqlockMetrics(chDriver.Metrics);

            double seconds = sw.Elapsed.TotalSeconds;
            double producedPerSec = totalProduced / seconds;
            double chProcessedPerSec = metricsSnapshot.ItemsProcessed / seconds;
            double chBandwidthMbSec = metricsSnapshot.BytesEgressed / seconds / (1024.0 * 1024.0);
            ulong httpSlabsSent = metricsSnapshot.Custom2;
            double avgEventsPerSlab =
                httpSlabsSent > 0 ? (double)metricsSnapshot.ItemsProcessed / httpSlabsSent : 0.0;

            Console.WriteLine(
                "\n=================================================================="
            );
            Console.WriteLine(" [METRICS] Benchmark Run Summary");
            Console.WriteLine("==================================================================");
            Console.WriteLine(
                $" Ingested by Engine:        {totalProduced, 15:N0} events ({producedPerSec, 12:N0} events/sec)"
            );
            Console.WriteLine(
                $" Dispatched to ClickHouse:  {metricsSnapshot.ItemsProcessed, 15:N0} events ({chProcessedPerSec, 12:N0} events/sec)"
            );
            Console.WriteLine(
                $" Inbound Engine Batches:    {metricsSnapshot.BatchesProcessed, 15:N0} batches"
            );
            Console.WriteLine(
                $" Physical HTTP Slabs Sent:  {httpSlabsSent, 15:N0} requests (~{avgEventsPerSlab:N0} events/slab)"
            );
            Console.WriteLine($" Network Wire Bandwidth:    {chBandwidthMbSec, 15:F2} MB/sec");
            Console.WriteLine($" Engine Inbound Drops:      {producerDrops, 15:N0} drops");
            Console.WriteLine(
                $" ClickHouse Driver Drops:   {metricsSnapshot.Custom0, 15:N0} drops (Backpressure protection)"
            );
            Console.WriteLine(
                $" Socket Reconnects/Errors:  {metricsSnapshot.Custom1, 15:N0} errors"
            );

            if (mode == ClickHouseStressMode.PacedTransit)
            {
                histogram.PrintSummary("Ingress-to-SPSC Queue Latency");
            }
        }
        finally
        {
            // Phase 3: Release unmanaged memory slabs and mappings after reading metrics
            bootstrapper?.Dispose();
            chDriver?.Dispose();

            if (pool != null)
            {
                NativeMemory.AlignedFree(pool);
            }
            NativeMemoryMap.UnlinkShared(shmName);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static EgressDriverMetrics ReadSeqlockMetrics(EgressDriverMetrics* m)
    {
        if (m == null)
            return default;

        EgressDriverMetrics result = default;
        var spin = new SpinWait();
        int attempts = 0;

        // Bounded spin: will never hang if a writer was interrupted
        while (attempts++ < 100_000)
        {
            uint v1 = Volatile.Read(ref m->Version);
            if ((v1 & 1) != 0)
            {
                spin.SpinOnce();
                continue;
            }

            Unsafe.CopyBlockUnaligned(
                Unsafe.AsPointer(ref result),
                m,
                (uint)sizeof(EgressDriverMetrics)
            );

            uint v2 = Volatile.Read(ref m->Version);
            if (v1 == v2 && (v1 & 1) == 0)
            {
                return result;
            }

            spin.SpinOnce();
        }

        // Fallback: copy the current state directly if timeout occurred
        Unsafe.CopyBlockUnaligned(
            Unsafe.AsPointer(ref result),
            m,
            (uint)sizeof(EgressDriverMetrics)
        );
        return result;
    }
}
