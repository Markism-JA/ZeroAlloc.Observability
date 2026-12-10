using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BenchmarkDotNet.Attributes;
using Memory.Collections.Spsc;
using Observability.Core;
using Observability.Core.Events;
using Observability.Probe.Primitives;

namespace Observability.Runtime.Probe.Benchmarks;

[MemoryDiagnoser]
[DisassemblyDiagnoser(printSource: true, maxDepth: 2)]
[SimpleJob(warmupCount: 10, iterationCount: 20)]
public unsafe class ProbeEmitMicrobenchmarks
{
    private const int _batchCount = 1000;
    private const int _ringCapacity = 65536;
    private const byte _targetHighwayId = 2;
    private const ushort _testNodeId = 101;
    private const uint _testTemplateId = 0x01000001;

    private SpscRing<EventEnvelope> _ring = null!;
    private DiagnosticGate* _gate;
    private EventEnvelope[] _drainBuffer = null!;

    [GlobalSetup]
    public void Setup()
    {
        _gate = (DiagnosticGate*)NativeMemory.AlignedAlloc((nuint)sizeof(DiagnosticGate), 64);
        Unsafe.InitBlockUnaligned(_gate, 0, (uint)sizeof(DiagnosticGate));

        _gate->SetGlobalLevel(DiagnosticLevel.Info);
        _gate->SetHighwayLevel(5, DiagnosticLevel.Warning);

        _ring = new SpscRing<EventEnvelope>(_ringCapacity);
        _drainBuffer = new EventEnvelope[_ringCapacity];
    }

    [IterationCleanup]
    public void CleanupIteration()
    {
        while (_ring.Drain(_drainBuffer) > 0) { }
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _ring.Dispose();
        if (_gate != null)
        {
            NativeMemory.AlignedFree(_gate);
            _gate = null;
        }
    }

    // ---------------------------------------------------------------------------
    // 1. Sub-Nanosecond Bailout Benchmarks (Unrolled to eliminate harness overhead)
    // ---------------------------------------------------------------------------

    [Benchmark(Baseline = true, OperationsPerInvoke = _batchCount)]
    public int Baseline_NoOp_Loop()
    {
        int accum = 0;
        for (int i = 0; i < _batchCount; i++)
        {
            accum ^= i;
        }
        return accum;
    }

    [Benchmark(OperationsPerInvoke = _batchCount)]
    public int Gate_Disabled_FastPath_Bailout()
    {
        // Target: ~0.8 - 1.2 ns per op
        // GlobalLevel = Info (4). Requested = Trace (6).
        // 1 L1 cache load + 1 cmp + predicted branch.
        int bailouts = 0;
        for (int i = 0; i < _batchCount; i++)
        {
            if (!_gate->IsEnabled(DiagnosticLevel.Trace, _targetHighwayId))
            {
                bailouts++;
            }
        }
        return bailouts;
    }

    [Benchmark(OperationsPerInvoke = _batchCount)]
    public int Gate_Disabled_HighwayOverride_Bailout()
    {
        // Target: ~1.2 - 1.8 ns per op
        // HasOverrides is set. Checks highway 5 which is set to Warning.
        const byte restrictedHighwayId = 5;
        int bailouts = 0;
        for (int i = 0; i < _batchCount; i++)
        {
            if (!_gate->IsEnabled(DiagnosticLevel.Info, restrictedHighwayId))
            {
                bailouts++;
            }
        }
        return bailouts;
    }

    // ---------------------------------------------------------------------------
    // 2. High-Frequency Emit Path (Unrolled 1000 claims per invoke)
    // ---------------------------------------------------------------------------

    [Benchmark(OperationsPerInvoke = _batchCount)]
    public int Gate_Enabled_Inlined_Ring_Commit_Batch1000()
    {
        // Ring has 65536 capacity. Emitting 1000 envelopes never fills the ring,
        // so zero drain occurs during the timed region.
        // It is cleaned up deterministically in [IterationCleanup].
        int committed = 0;
        var templateId = _testTemplateId;
        var nodeId = _testNodeId;
        var highwayId = _targetHighwayId;

        for (int i = 0; i < _batchCount; i++)
        {
            if (_gate->IsEnabled(DiagnosticLevel.Info, highwayId))
            {
                if (_ring.TryGetWritePointer(out EventEnvelope* slot))
                {
                    *slot = new EventEnvelope(
                        timestampNs: 123456789L,
                        templateId: templateId,
                        nodeId: nodeId,
                        highwayId: highwayId,
                        level: (byte)DiagnosticLevel.Info,
                        arg0: (ulong)i,
                        arg1: 0x99AABBCCDDEEFF00UL
                    );

                    _ring.CommitWrite();
                    committed++;
                }
            }
        }

        // Keep ring drained between invokes if BDN runs multiple iterations back-to-back
        if (_ring.Capacity > 30000)
        {
            _ring.Drain(_drainBuffer);
        }

        return committed;
    }
}
