using System.Runtime.InteropServices;
using Observability.Runtime.Egress.MacroHarness.Native;

namespace Observability.Runtime.Egress.MacroHarness.Probes;

public static unsafe class ContentionProbe
{
    public static void Run(int cpuA = 0, int cpuB = 1, int saturatorCpu = 2)
    {
        Console.WriteLine("\n==================================================================");
        Console.WriteLine(
            $" [PROBE] Cross-Core Interference (Ping-Pong C{cpuA}->C{cpuB} under C{saturatorCpu} Saturation)"
        );
        Console.WriteLine("==================================================================");

        int running = 1;
        var saturatorThread = new Thread(() =>
        {
            LinuxAffinity.PinCurrentThread(saturatorCpu);
            byte* memory = (byte*)NativeMemory.AlignedAlloc(1024 * 1024 * 16, 64); // 16MB (Exceeds L3 cache)
            ulong x = 0;
            while (Volatile.Read(ref running) != 0)
            {
                // Stream writes to thrash L3 cache lines and saturate memory bus
                for (int i = 0; i < 16 * 1024 * 1024; i += 64)
                {
                    *(ulong*)(memory + i) = ++x;
                }
            }
            NativeMemory.AlignedFree(memory);
        })
        {
            IsBackground = true,
        };

        saturatorThread.Start();
        Thread.Sleep(50); // Allow saturator to ramp up

        // Run Ping-Pong under memory bus congestion
        CorePingPongProbe.Run(cpuA, cpuB, iterations: 500_000);

        Volatile.Write(ref running, 0);
        saturatorThread.Join();
    }
}
