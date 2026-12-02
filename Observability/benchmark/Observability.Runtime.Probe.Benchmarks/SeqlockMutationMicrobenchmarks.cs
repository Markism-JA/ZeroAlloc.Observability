using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BenchmarkDotNet.Attributes;
using Observability.Probe.Primitives.Metric;

namespace Observability.Runtime.Probe.Benchmarks;

[MemoryDiagnoser]
[DisassemblyDiagnoser(printSource: true, maxDepth: 2)]
[SimpleJob(warmupCount: 10, iterationCount: 20)]
public unsafe class SeqlockMutationMicrobenchmarks
{
    private const int _batchCount = 1000;

    [StructLayout(LayoutKind.Sequential, Pack = 8, Size = 32)]
    public struct CombatEntityMetrics
    {
        public ulong TotalDamageDealt;
        public ulong TotalHealingReceived;
        public uint ActiveBuffCount;
        public uint TargetEntityId;
        public ulong LastActionTimestampNs;
    }

    private MetricSnapshotSlot* _slot;
    private CombatEntityMetrics* _rawMemory;

    [GlobalSetup]
    public void Setup()
    {
        // 1. Carve 128B aligned MetricSnapshotSlot
        _slot = (MetricSnapshotSlot*)
            NativeMemory.AlignedAlloc((nuint)sizeof(MetricSnapshotSlot), 64);
        Unsafe.InitBlockUnaligned(_slot, 0, (uint)sizeof(MetricSnapshotSlot));
        MetricSnapshotSlot.Initialize<CombatEntityMetrics>(
            _slot,
            metricTypeId: 0x4001,
            nodeId: 1,
            highwayId: 0
        );

        // 2. Carve raw baseline target
        _rawMemory = (CombatEntityMetrics*)
            NativeMemory.AlignedAlloc((nuint)sizeof(CombatEntityMetrics), 64);
        Unsafe.InitBlockUnaligned(_rawMemory, 0, (uint)sizeof(CombatEntityMetrics));
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        if (_slot != null)
        {
            NativeMemory.AlignedFree(_slot);
            _slot = null;
        }

        if (_rawMemory != null)
        {
            NativeMemory.AlignedFree(_rawMemory);
            _rawMemory = null;
        }
    }

    [Benchmark(Baseline = true, OperationsPerInvoke = _batchCount)]
    public ulong RawStruct_Unsynchronized_Write()
    {
        // Baseline: pure memory blit without barriers or lockless synchronization
        CombatEntityMetrics* raw = _rawMemory;
        for (int i = 0; i < _batchCount; i++)
        {
            raw->TotalDamageDealt += 150;
            raw->TotalHealingReceived += 50;
            raw->ActiveBuffCount = 4;
            raw->TargetEntityId = 1002;
            raw->LastActionTimestampNs = 123456789L;
        }
        return raw->TotalDamageDealt;
    }

    [Benchmark(OperationsPerInvoke = _batchCount)]
    public ulong Metric_Seqlock_OpenWrite_Commit()
    {
        // Target: < 4.0 ns
        // Sequence:
        // 1. Odd sequence increment + Thread.MemoryBarrier
        // 2. 32-byte payload field update
        // 3. Even sequence increment + Thread.MemoryBarrier
        MetricSnapshotSlot* slot = _slot;
        for (int i = 0; i < _batchCount; i++)
        {
            using var scope = slot->OpenWrite<CombatEntityMetrics>(123456789L);
            scope.Value.TotalDamageDealt += 150;
            scope.Value.TotalHealingReceived += 50;
            scope.Value.ActiveBuffCount = 4;
            scope.Value.TargetEntityId = 1002;
            scope.Value.LastActionTimestampNs = 123456789L;
        }
        return slot->Sequence;
    }

    [Benchmark(OperationsPerInvoke = _batchCount)]
    public bool Metric_Seqlock_TryRead_Snapshot()
    {
        // Target: < 3.0 ns
        // Simulates Harvester Thread polling during steady-state simulation
        MetricSnapshotSlot* slot = _slot;
        bool allSucceeded = true;
        for (int i = 0; i < _batchCount; i++)
        {
            allSucceeded &= slot->TryRead(out CombatEntityMetrics snapshot, maxRetries: 2);
        }
        return allSucceeded;
    }
}
