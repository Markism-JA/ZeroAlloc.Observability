using System.Diagnostics;
using System.Runtime.InteropServices;
using Observability.Runtime.Egress.MacroHarness.Metrics;
using Observability.Runtime.Egress.MacroHarness.Native;

namespace Observability.Runtime.Egress.MacroHarness.Probes;

public static unsafe class CorePingPongProbe
{
    // Pad to 128 bytes: FlagA on Cache Line 0, FlagB on Cache Line 1 (Zero False Sharing)
    [StructLayout(LayoutKind.Explicit, Size = 128)]
    private struct CoreMailbox
    {
        [FieldOffset(0)]
        public int FlagA;

        [FieldOffset(64)]
        public int FlagB;
    }

    public static void Run(int cpuA, int cpuB, int iterations = 500_000)
    {
        Console.WriteLine("\n==================================================================");
        Console.WriteLine(
            $" [PROBE] Ping-Pong Latency: CPU {cpuA} -> CPU {cpuB} ({iterations:N0} roundtrips)"
        );
        Console.WriteLine("==================================================================");

        var histogram = new LatencyHistogram();
        var mailbox = (CoreMailbox*)NativeMemory.AlignedAlloc((nuint)sizeof(CoreMailbox), 64);
        mailbox->FlagA = 0;
        mailbox->FlagB = 0;

        double timestampToNs = 1_000_000_000.0 / Stopwatch.Frequency;
        using var startGate = new ManualResetEventSlim(false);
        using var doneSignal = new ManualResetEventSlim(false);

        const int warmupCount = 10_000;

        // Core B (Reflector)
        var threadB = new Thread(() =>
        {
            LinuxAffinity.PinCurrentThread(cpuB);
            startGate.Wait();

            // 1. Symmetric Warmup
            for (int i = 1; i <= warmupCount; i++)
            {
                while (Volatile.Read(ref mailbox->FlagA) != i)
                    Thread.SpinWait(4);
                Volatile.Write(ref mailbox->FlagB, i);
            }

            // 2. Symmetric Measurement Run
            for (int i = 1; i <= iterations; i++)
            {
                while (Volatile.Read(ref mailbox->FlagA) != -i)
                    Thread.SpinWait(4);
                Volatile.Write(ref mailbox->FlagB, -i);
            }
        })
        {
            IsBackground = true,
            Name = "PingPong-Reflector",
        };

        // Core A (Initiator / Timer)
        var threadA = new Thread(() =>
        {
            LinuxAffinity.PinCurrentThread(cpuA);
            startGate.Wait();

            // 1. Symmetric Warmup
            for (int i = 1; i <= warmupCount; i++)
            {
                Volatile.Write(ref mailbox->FlagA, i);
                while (Volatile.Read(ref mailbox->FlagB) != i)
                    Thread.SpinWait(4);
            }

            // 2. Symmetric Measurement Run (negative sequence to distinguish from warmup)
            for (int i = 1; i <= iterations; i++)
            {
                long start = Stopwatch.GetTimestamp();
                Volatile.Write(ref mailbox->FlagA, -i);

                while (Volatile.Read(ref mailbox->FlagB) != -i)
                {
                    Thread.SpinWait(4);
                }

                long stop = Stopwatch.GetTimestamp();

                long roundTripNs = (long)((stop - start) * timestampToNs);
                histogram.Record(roundTripNs / 2);
            }

            doneSignal.Set();
        })
        {
            IsBackground = true,
            Name = "PingPong-Initiator",
        };

        threadB.Start();
        threadA.Start();
        startGate.Set();

        if (!doneSignal.Wait(TimeSpan.FromSeconds(5)))
        {
            Console.WriteLine("[ERROR] Ping-pong probe timed out after 5 seconds!");
        }
        else
        {
            threadA.Join();
            threadB.Join();

            string topologyDesc =
                (cpuA % 2 == cpuB % 2)
                    ? "SMT Siblings (Shared Pipeline / L1-L2)"
                    : "Distinct Physical Cores (L3 Cache Interconnect)";

            histogram.PrintSummary($"One-Way Handoff: CPU {cpuA} -> CPU {cpuB} ({topologyDesc})");
        }

        NativeMemory.AlignedFree(mailbox);
    }
}
