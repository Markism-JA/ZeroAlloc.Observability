using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BenchmarkDotNet.Attributes;
using Observability.Core.Protocol;

namespace Observability.Runtime.Egress.Benchmarks.Benchmark;

public unsafe class DriverDemuxBenchmarks
{
    private ulong _activeMask;
    private ulong _routeMask;
    private DriverEntry* _drivers;

    [StructLayout(LayoutKind.Sequential)]
    private struct DriverEntry
    {
        public void* Context;
        public delegate* unmanaged[Cdecl]<
            void*,
            ObservabilityBatchHeader*,
            void*,
            int,
            void> Callback;
    }

    [GlobalSetup]
    public void Setup()
    {
        // 4 drivers registered on slots 0, 1, 4, 7
        _activeMask = (1UL << 0) | (1UL << 1) | (1UL << 4) | (1UL << 7);
        _routeMask = EgressRouteMask.All;

        _drivers = (DriverEntry*)NativeMemory.AlignedAlloc((nuint)(64 * sizeof(DriverEntry)), 64);
        for (int i = 0; i < 64; i++)
        {
            _drivers[i] = new DriverEntry { Context = null, Callback = &StubCallback };
        }
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        NativeMemory.AlignedFree(_drivers);
    }

    [Benchmark(Description = "Demuxer: TZCNT + BLSR Bitmask Traversal (4 Matched Drivers)")]
    public int Bench_BitmaskDemux()
    {
        ulong targets = _activeMask & _routeMask;
        int dispatched = 0;

        while (targets != 0)
        {
            int slot = BitOperations.TrailingZeroCount(targets);
            _drivers[slot].Callback(_drivers[slot].Context, null, null, 1);
            dispatched++;
            targets &= targets - 1; // Lowers to hardware BLSR instruction
        }

        return dispatched;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void StubCallback(
        void* ctx,
        ObservabilityBatchHeader* header,
        void* data,
        int count
    )
    {
        // No-op invocation to isolate bit-scan and indirect call overhead
    }
}
