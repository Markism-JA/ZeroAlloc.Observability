using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using BenchmarkDotNet.Attributes;
using Observability.Core.Metrics;
using Observability.Probe.Primitives.Metric;

namespace Observability.Runtime.Probe.Benchmarks;

[MemoryDiagnoser]
[DisassemblyDiagnoser(printSource: true, maxDepth: 2)]
[SimpleJob(warmupCount: 10, iterationCount: 20)]
public unsafe class HarvesterSweepMicrobenchmarks
{
    private const int _slabCapacity = 4096;
    private MetricSnapshotSlot* _slab;
    private MetricSnapshotFrame* _scratchpad;

    [GlobalSetup]
    public void Setup()
    {
        // 4096 slots * 128 bytes = 512 KB slab (exceeds L1D, fits in L2)
        _slab = (MetricSnapshotSlot*)
            NativeMemory.AlignedAlloc((nuint)(_slabCapacity * sizeof(MetricSnapshotSlot)), 64);
        Unsafe.InitBlockUnaligned(_slab, 0, (uint)(_slabCapacity * sizeof(MetricSnapshotSlot)));

        _scratchpad = (MetricSnapshotFrame*)
            NativeMemory.AlignedAlloc((nuint)(512 * sizeof(MetricSnapshotFrame)), 64);

        // Populate every 4th slot as Active to simulate real sparse workloads
        for (int i = 0; i < _slabCapacity; i++)
        {
            if ((i & 3) == 0)
            {
                _slab[i].Flags = (byte)MetricSlotFlags.Active;
                _slab[i].Sequence = 2; // Even sequence (clean read)
                _slab[i].MetricTypeId = (ushort)(1000 + (i & 0xFF));
                _slab[i].NodeId = 1;
                _slab[i].HighwayId = 0;
                _slab[i].PayloadSize = 32;
                _slab[i].LastUpdatedNs = 123456789L;
            }
        }
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        if (_slab != null)
        {
            NativeMemory.AlignedFree(_slab);
            _slab = null;
        }

        if (_scratchpad != null)
        {
            NativeMemory.AlignedFree(_scratchpad);
            _scratchpad = null;
        }
    }

    [Benchmark(Baseline = true)]
    public int Sweep_NoPrefetch()
    {
        return ExecuteSweep(lookahead: 0);
    }

    [Benchmark]
    [Arguments(2)]
    [Arguments(4)]
    [Arguments(8)]
    public int Sweep_WithHardwarePrefetch(int lookahead)
    {
        return ExecuteSweep(lookahead);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int ExecuteSweep(int lookahead)
    {
        int count = 0;
        int maxFrames = 512;
        MetricSnapshotSlot* baseSlab = _slab;
        MetricSnapshotFrame* scratch = _scratchpad;

        for (int i = 0; i < _slabCapacity; i++)
        {
            if (lookahead > 0 && Sse.IsSupported && i + lookahead < _slabCapacity)
            {
                MetricSnapshotSlot* next = baseSlab + (i + lookahead);
                Sse.Prefetch0(next);
                Sse.Prefetch0((byte*)next + 64);
            }

            MetricSnapshotSlot* slot = baseSlab + i;

            if ((Volatile.Read(ref slot->Flags) & (byte)MetricSlotFlags.Active) == 0)
                continue;

            uint seq = slot->BeginRead();
            if ((seq & 1) != 0)
                continue;

            MetricSnapshotFrame* dest = scratch + count;
            dest->TimestampNs = slot->LastUpdatedNs;
            dest->MetricTypeId = slot->MetricTypeId;
            dest->NodeId = slot->NodeId;
            dest->HighwayId = slot->HighwayId;
            dest->PayloadSize = (byte)slot->PayloadSize;

            Buffer.MemoryCopy(slot->GetPayloadPtr(), dest->Payload, 64, slot->PayloadSize);

            if (slot->ValidateRead(seq))
            {
                count++;
                if (count >= maxFrames)
                {
                    count = 0; // Simulate batch emission rollover
                }
            }
        }

        return count;
    }
}
