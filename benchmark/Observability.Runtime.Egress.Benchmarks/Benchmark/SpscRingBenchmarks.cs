using System.Runtime.InteropServices;
using BenchmarkDotNet.Attributes;
using Memory.Collections.Spsc;
using Observability.Runtime.Egress.Engine;

namespace Observability.Runtime.Egress.Benchmarks.Benchmark;

public unsafe class SpscRingBenchmarks
{
    private const int RingCapacity = 8192;
    private const int ChunkSize = 256;

    private NativeSpscRing<EgressWireBatch>* _ring;
    private EgressWireBatch[] _drainBuffer = null!;
    private EgressWireBatch _sampleBatch;

    [GlobalSetup]
    public void Setup()
    {
        _ring = (NativeSpscRing<EgressWireBatch>*)
            NativeMemory.AlignedAlloc((nuint)sizeof(NativeSpscRing<EgressWireBatch>), 64);

        *_ring = new NativeSpscRing<EgressWireBatch>();
        _drainBuffer = new EgressWireBatch[ChunkSize];

        // Dummy payload pointer
        _sampleBatch = new EgressWireBatch((byte*)0xDEADBEEF, 80, ulong.MaxValue);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        NativeMemory.AlignedFree(_ring);
    }

    [IterationSetup(Target = nameof(Bench_TryEnqueue_Amortized))]
    public void ResetRingForEnqueue()
    {
        // Drain ring clean before each iteration
        fixed (EgressWireBatch* p = _drainBuffer)
        {
            while (_ring->Drain(new Span<EgressWireBatch>(p, ChunkSize)) > 0) { }
        }
    }

    [IterationSetup(Target = nameof(Bench_Drain_Chunk256))]
    public void PopulateRingForDrain()
    {
        for (int i = 0; i < ChunkSize; i++)
        {
            _ring->TryEnqueue(in _sampleBatch);
        }
    }

    [Benchmark(
        Description = "NativeSpscRing: TryEnqueue (Single-Item Hot Path)",
        OperationsPerInvoke = 64
    )]
    public void Bench_TryEnqueue_Amortized()
    {
        // Unroll 64 sequential enqueues to amortize loop counter overhead
        for (int i = 0; i < 64; i++)
        {
            _ring->TryEnqueue(in _sampleBatch);
        }
    }

    [Benchmark(Description = "NativeSpscRing: Drain (Vectorized Bulk 256-Item Chunk)")]
    public int Bench_Drain_Chunk256()
    {
        fixed (EgressWireBatch* p = _drainBuffer)
        {
            return _ring->Drain(new Span<EgressWireBatch>(p, ChunkSize));
        }
    }
}
