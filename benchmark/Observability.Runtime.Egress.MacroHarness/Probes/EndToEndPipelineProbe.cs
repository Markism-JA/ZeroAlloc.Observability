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

public enum EgressTuneProfile
{
    /// <summary>
    /// FlushIntervalMs = 0: Flushes immediately on every drained batch.
    /// Prioritizes sub-microsecond transit time and eliminates tail spikes (p99/p99.9).
    /// </summary>
    UltraLowLatency,

    /// <summary>
    /// FlushIntervalMs = 1: Buffers batches across a 1ms timer window.
    /// Prioritizes maximum bulk throughput (ops/sec) at the expense of buffering delay.
    /// </summary>
    MaxThroughput,
}

public static unsafe class EndToEndPipelineProbe
{
    private const string SegmentPrefix = "macro_e2e_shm";
    private const ushort NodeId = 99;
    private const int InboundCapacity = 16384;
    private const int WindowCapacity = 32768;

    public static void RunAll(
        int producerCpu = 0,
        int daemonCpu = 1,
        int readerCpu = 3,
        int durationMs = 3000
    )
    {
        Run(EgressTuneProfile.UltraLowLatency, producerCpu, daemonCpu, readerCpu, durationMs);
        Run(EgressTuneProfile.MaxThroughput, producerCpu, daemonCpu, readerCpu, durationMs);
    }

    public static void Run(
        EgressTuneProfile profile = EgressTuneProfile.UltraLowLatency,
        int producerCpu = 0,
        int daemonCpu = 1,
        int readerCpu = 3,
        int durationMs = 3000
    )
    {
        int flushIntervalMs = profile == EgressTuneProfile.UltraLowLatency ? 0 : 1;

        Console.WriteLine("\n==================================================================");
        Console.WriteLine(
            $" [PROBE] E2E Pipeline: Producer(C{producerCpu}) -> Daemon(C{daemonCpu}) -> Reader(C{readerCpu})"
        );
        Console.WriteLine(
            $" Profile: {profile} (FlushIntervalMs = {flushIntervalMs}, Duration: {durationMs:N0} ms)"
        );
        Console.WriteLine("==================================================================");

        string shmName = $"{SegmentPrefix}_{NodeId}";
        NativeMemoryMap.UnlinkShared(shmName);

        var hostOpts = EgressHostOptions.Default with
        {
            NodeId = NodeId,
            SegmentName = shmName,
            InboundPortCount = 1,
            InboundRingCapacity = InboundCapacity,
            TelemetryEventCapacity = WindowCapacity,
            FlushIntervalMs = flushIntervalMs,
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
        var histogram = new LatencyHistogram();

        // Ensure poolSize >= InboundRingCapacity to eliminate wire-pointer aliasing
        const int poolSize = InboundCapacity;
        int batchBytes = ObservabilityBatchHeader.HeaderSize + sizeof(EventEnvelope);
        byte* pool = (byte*)NativeMemory.AlignedAlloc((nuint)(poolSize * batchBytes), 64);
        NativeMemory.Clear(pool, (nuint)(poolSize * batchBytes));

        int running = 1;
        long totalProduced = 0;
        long totalConsumed = 0;
        long totalDropped = 0;

        using var readyGate = new CountdownEvent(2);
        using var startGate = new ManualResetEventSlim(false);

        // 1. Reader Thread (Out-of-band consumer)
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
                int count = session.ReadMergedEvents(
                    batch,
                    in tier1,
                    in tier2,
                    null,
                    out long dropped
                );

                long now = Stopwatch.GetTimestamp();
                totalDropped += dropped;
                totalConsumed += count;

                for (int i = 0; i < count; i++)
                {
                    long latencyNs = (long)((now - batch[i].TimestampNs) * timestampToNs);
                    histogram.Record(latencyNs);
                }

                if (count == 0)
                {
                    Thread.SpinWait(4);
                }
            }
        })
        {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
            Name = "E2E-Reader",
        };

        // 2. Producer Thread (Ingress driver)
        var producerThread = new Thread(() =>
        {
            LinuxAffinity.PinCurrentThread(producerCpu);
            readyGate.Signal();
            startGate.Wait();

            ulong seq = 1;
            while (Volatile.Read(ref running) != 0)
            {
                byte* cur = pool + ((seq & (poolSize - 1)) * (ulong)batchBytes);
                *(ObservabilityBatchHeader*)cur = new ObservabilityBatchHeader(
                    ObservabilityKind.Events,
                    itemCount: 1
                );
                var env = (EventEnvelope*)(cur + ObservabilityBatchHeader.HeaderSize);

                *env = new EventEnvelope(
                    timestampNs: Stopwatch.GetTimestamp(),
                    templateId: 100,
                    nodeId: NodeId,
                    highwayId: 0,
                    level: (byte)DiagnosticLevel.Info,
                    arg0: seq,
                    arg1: 0
                );

                while (
                    !sink.Enqueue(cur, batchBytes, EgressRouteMask.All)
                    && Volatile.Read(ref running) != 0
                )
                {
                    Thread.SpinWait(4);
                }

                seq++;
                totalProduced++;

                // Pacing throttle: spin every 8 dispatches to maintain steady ingestion
                if ((seq & 0x07) == 0)
                {
                    Thread.SpinWait(10);
                }
            }
        })
        {
            IsBackground = true,
            Name = "E2E-Producer",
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

            double seconds = durationMs / 1000.0;
            double sustainedOpsSec = totalConsumed / seconds;

            Console.WriteLine(
                $" Produced: {totalProduced:N0} | Consumed: {totalConsumed:N0} | Dropped: {totalDropped:N0}"
            );
            Console.WriteLine($" Sustained E2E Throughput: {sustainedOpsSec:N0} events/sec");
            histogram.PrintSummary($"Glass-to-Glass Latency ({profile})");
        }
        finally
        {
            NativeMemory.AlignedFree(pool);
            NativeMemoryMap.UnlinkShared(shmName);
        }
    }
}
