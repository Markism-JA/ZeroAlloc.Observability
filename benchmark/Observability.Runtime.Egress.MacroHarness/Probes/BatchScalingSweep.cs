using System.Diagnostics;
using System.Runtime.InteropServices;
using Memory.Collections.Spsc;
using Observability.Core.Metrics;
using Observability.Core.Protocol;
using Observability.Runtime.Egress.Engine;
using Observability.Runtime.Egress.MacroHarness.Native;
using Observability.Runtime.Egress.SharedMemory;

namespace Observability.Runtime.Egress.MacroHarness.Probes;

public static unsafe class BatchScalingSweep
{
    private const int _benchDurationMs = 2000;
    private const int _ringCapacity = 8192;

    public static void Run(int producerCpu = 0, int daemonCpu = 1)
    {
        Console.WriteLine("\n==================================================================");
        Console.WriteLine(
            $" [PROBE] Batch-Size Scaling Sweep (Producer CPU {producerCpu} -> Daemon CPU {daemonCpu})"
        );
        Console.WriteLine("==================================================================");
        Console.WriteLine(
            $" {"Batch Size (N)", -15} | {"Dispatches/sec", -15} | {"Events/sec", -15} | {"Bandwidth", -12} | {"Dispatch Δt", -12}"
        );
        Console.WriteLine(new string('-', 82));

        int[] batchSizes = [1, 2, 4, 8, 16, 32, 64, 128, 256];

        foreach (int batchSize in batchSizes)
        {
            RunSingleBatchBenchmark(producerCpu, daemonCpu, batchSize);
        }
    }

    private static void RunSingleBatchBenchmark(int producerCpu, int daemonCpu, int batchSize)
    {
        using var store = new LatestMetricStore();

        NativeSpscRing<EgressWireBatch>* ring = null;
        byte* wireBuffer = null;
        EgressWireBatch* pChunk = null;

        try
        {
            // Allocate ring control block and backing buffer via kernel factory
            ring = NativeSpscRing<EgressWireBatch>.Allocate(_ringCapacity);

            int payloadBytes =
                ObservabilityBatchHeader.HeaderSize + (batchSize * sizeof(MetricSnapshotFrame));
            wireBuffer = (byte*)NativeMemory.AlignedAlloc((nuint)payloadBytes, 64);
            NativeMemory.Clear(wireBuffer, (nuint)payloadBytes);

            var header = (ObservabilityBatchHeader*)wireBuffer;
            *header = new ObservabilityBatchHeader(
                batchKind: ObservabilityKind.Metrics,
                itemCount: (ushort)batchSize,
                flags: 0
            );

            var frames = (MetricSnapshotFrame*)(wireBuffer + ObservabilityBatchHeader.HeaderSize);
            for (int i = 0; i < batchSize; i++)
            {
                frames[i].MetricTypeId = (ushort)(0x0100 + (i & 15));
                frames[i].TimestampNs = 123456789;
                frames[i].PayloadSize = 32;
            }

            var sampleBatch = new EgressWireBatch(wireBuffer, payloadBytes, ulong.MaxValue);

            // Pre-allocate drain scratch space
            const int drainChunkCap = 256;
            pChunk = (EgressWireBatch*)
                NativeMemory.AlignedAlloc((nuint)(drainChunkCap * sizeof(EgressWireBatch)), 64);

            int running = 1;
            long daemonConsumedBatches = 0;

            using var producerReady = new ManualResetEventSlim(false);
            using var daemonReady = new ManualResetEventSlim(false);

            // Aggregator Daemon Thread (Physical Core 1)
            var daemonThread = new Thread(() =>
            {
                LinuxAffinity.PinCurrentThread(daemonCpu);
                daemonReady.Set();

                var chunkSpan = new Span<EgressWireBatch>(pChunk, drainChunkCap);

                while (Volatile.Read(ref running) != 0)
                {
                    int drained = ring->Drain(chunkSpan);
                    if (drained == 0)
                    {
                        Thread.SpinWait(4);
                        continue;
                    }

                    for (int i = 0; i < drained; i++)
                    {
                        EgressWireBatch batch = chunkSpan[i];
                        var batchHeader = (ObservabilityBatchHeader*)batch.Ptr;
                        var batchFrames = (MetricSnapshotFrame*)(
                            batch.Ptr + ObservabilityBatchHeader.HeaderSize
                        );
                        store.UpdateBatch(batchFrames, batchHeader->ItemCount);
                    }

                    daemonConsumedBatches += drained;
                }

                // Drain residual batches
                int remaining;
                while ((remaining = ring->Drain(chunkSpan)) > 0)
                {
                    daemonConsumedBatches += remaining;
                }
            })
            {
                IsBackground = true,
                Name = "BatchScalingSweep-Daemon",
            };

            // Producer Simulation Thread (Physical Core 0)
            var producerThread = new Thread(() =>
            {
                LinuxAffinity.PinCurrentThread(producerCpu);
                producerReady.Set();

                while (Volatile.Read(ref running) != 0)
                {
                    while (!ring->TryEnqueue(in sampleBatch) && Volatile.Read(ref running) != 0)
                    {
                        Thread.SpinWait(4);
                    }
                }
            })
            {
                IsBackground = true,
                Name = "BatchScalingSweep-Producer",
            };

            daemonThread.Start();
            producerThread.Start();

            producerReady.Wait();
            daemonReady.Wait();

            var sw = Stopwatch.StartNew();
            Thread.Sleep(_benchDurationMs);
            Volatile.Write(ref running, 0);

            producerThread.Join();
            daemonThread.Join();
            sw.Stop();

            double seconds = sw.Elapsed.TotalSeconds;
            long consumedBatches = Volatile.Read(ref daemonConsumedBatches);
            double dispatchesPerSec = consumedBatches / seconds;
            double eventsPerSec = dispatchesPerSec * batchSize;
            double megabytesPerSec = dispatchesPerSec * payloadBytes / (1024.0 * 1024.0);
            double dispatchIntervalNs =
                dispatchesPerSec > 0 ? 1_000_000_000.0 / dispatchesPerSec : double.PositiveInfinity;

            Console.WriteLine(
                $" {batchSize, -15} |"
                    + $" {dispatchesPerSec, 12:N0} /s |"
                    + $" {eventsPerSec, 12:N0} /s |"
                    + $" {megabytesPerSec, 9:F1} MB/s |"
                    + $" {dispatchIntervalNs, 8:F1} ns"
            );
        }
        finally
        {
            if (pChunk != null)
                NativeMemory.AlignedFree(pChunk);

            if (wireBuffer != null)
                NativeMemory.AlignedFree(wireBuffer);

            if (ring != null)
                NativeSpscRing<EgressWireBatch>.Free(ring);
        }
    }
}
