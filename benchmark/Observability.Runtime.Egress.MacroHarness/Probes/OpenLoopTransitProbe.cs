using System.Diagnostics;
using System.Runtime.InteropServices;
using Observability.Core;
using Observability.Core.Events;
using Observability.Core.Protocol;
using Observability.Reader.Client;
using Observability.Reader.Discovery;
using Observability.Reader.Filtering;
using Observability.Runtime.Egress.Hosting;
using Observability.Runtime.Egress.MacroHarness.Metrics;
using Observability.Runtime.Egress.MacroHarness.Native;
using Platform.Memory;

namespace Observability.Runtime.Egress.MacroHarness.Probes;

public static unsafe class OpenLoopTransitProbe
{
    private const string SegmentPrefix = "macro_open_loop_shm";
    private const ushort NodeId = 98;

    public static void Run(
        int targetOpsPerSec = 1_000_000,
        int producerCpu = 0,
        int daemonCpu = 1,
        int readerCpu = 3,
        int durationMs = 3000
    )
    {
        Console.WriteLine("\n==================================================================");
        Console.WriteLine(
            $" [PROBE] Open-Loop Unloaded Transit Latency @ {targetOpsPerSec:N0} ops/sec"
        );
        Console.WriteLine(
            $" Pacing Interval: {1_000_000_000.0 / targetOpsPerSec:F1} ns | Target: Unloaded Transit Baseline"
        );
        Console.WriteLine("==================================================================");

        string shmName = $"{SegmentPrefix}_{NodeId}";
        NativeMemoryMap.UnlinkShared(shmName);

        var hostOpts = EgressHostOptions.Default with
        {
            NodeId = NodeId,
            SegmentName = shmName,
            InboundPortCount = 1,
            InboundRingCapacity = 16384,
            TelemetryEventCapacity = 32768,
            FlushIntervalMs = 0, // Immediate flush to measure pure transit
        };

        using var bootstrapper = EgressBootstrapper.Boot(hostOpts);

        var discoveryOpts = new ClusterDiscoveryOptions
        {
            SegmentPrefix = SegmentPrefix,
            MaxDiscoveredNodes = 2,
        };

        using var session = new ClusterReaderSession(in discoveryOpts);
        Span<NodeTransition> trans = stackalloc NodeTransition[2];
        session.PollTopology(trans);

        var sink = bootstrapper.AcquireIngestSink(0);
        var transitHistogram = new LatencyHistogram();

        const int poolSize = 16384;
        int batchBytes = ObservabilityBatchHeader.HeaderSize + sizeof(EventEnvelope);
        byte* pool = (byte*)NativeMemory.AlignedAlloc((nuint)(poolSize * batchBytes), 64);
        NativeMemory.Clear(pool, (nuint)(poolSize * batchBytes));

        int running = 1;
        long totalEmitted = 0;
        long totalRead = 0;
        long backpressureDrops = 0;

        using var readyGate = new CountdownEvent(2);
        using var startGate = new ManualResetEventSlim(false);

        // 1. Reader Thread
        var readerThread = new Thread(() =>
        {
            LinuxAffinity.PinCurrentThread(readerCpu);
            readyGate.Signal();
            startGate.Wait();

            Span<EventEnvelope> batch = stackalloc EventEnvelope[128];
            var tier1 = EventFilterDescriptor.CreateDefault();
            var tier2 = new EventSemanticGrepDescriptor();
            double timestampToNs = 1_000_000_000.0 / Stopwatch.Frequency;

            while (Volatile.Read(ref running) != 0)
            {
                int count = session.ReadMergedEvents(batch, in tier1, in tier2, null, out _);
                long now = Stopwatch.GetTimestamp();

                for (int i = 0; i < count; i++)
                {
                    long transitNs = (long)((now - batch[i].TimestampNs) * timestampToNs);
                    transitHistogram.Record(transitNs);
                }

                totalRead += count;
                if (count == 0)
                    Thread.SpinWait(4);
            }
        })
        {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
        };

        // 2. Open-Loop Paced Producer Thread
        var producerThread = new Thread(() =>
        {
            LinuxAffinity.PinCurrentThread(producerCpu);
            readyGate.Signal();
            startGate.Wait();

            long intervalTicks = (long)(Stopwatch.Frequency / (double)targetOpsPerSec);
            long nextScheduledTick = Stopwatch.GetTimestamp();
            ulong seq = 1;

            while (Volatile.Read(ref running) != 0)
            {
                // Busy-spin until scheduled target tick arrives
                while (Stopwatch.GetTimestamp() < nextScheduledTick)
                {
                    Thread.SpinWait(2);
                }

                byte* cur = pool + ((seq & (poolSize - 1)) * (ulong)batchBytes);
                *(ObservabilityBatchHeader*)cur = new ObservabilityBatchHeader(
                    ObservabilityKind.Events,
                    1
                );
                var env = (EventEnvelope*)(cur + ObservabilityBatchHeader.HeaderSize);

                // Stamp actual injection time
                *env = new EventEnvelope(
                    timestampNs: Stopwatch.GetTimestamp(),
                    templateId: 100,
                    nodeId: NodeId,
                    highwayId: 0,
                    level: (byte)DiagnosticLevel.Info,
                    arg0: seq,
                    arg1: 0
                );

                if (sink.Enqueue(cur, batchBytes, EgressRouteMask.All))
                {
                    seq++;
                    totalEmitted++;
                }
                else
                {
                    backpressureDrops++;
                }

                // Advance schedule tick strictly (open-loop baseline)
                nextScheduledTick += intervalTicks;
            }
        })
        {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
        };

        try
        {
            readerThread.Start();
            producerThread.Start();

            readyGate.Wait();
            startGate.Set();

            Thread.Sleep(durationMs);
            Volatile.Write(ref running, 0);

            producerThread.Join();
            readerThread.Join();

            double actualRate = totalRead / (durationMs / 1000.0);
            Console.WriteLine(
                $" Emitted: {totalEmitted:N0} | Read: {totalRead:N0} | Overrun Drops: {backpressureDrops:N0}"
            );
            Console.WriteLine($" Effective Sample Rate: {actualRate:N0} events/sec");
            transitHistogram.PrintSummary("Pure Unloaded Transit Latency (Queue Depth ~ 0)");
        }
        finally
        {
            NativeMemory.AlignedFree(pool);
            NativeMemoryMap.UnlinkShared(shmName);
        }
    }
}
