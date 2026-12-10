using System.Runtime.InteropServices;
using BenchmarkDotNet.Attributes;
using Observability.Core.Metrics;
using Observability.Runtime.Egress.SharedMemory;

namespace Observability.Runtime.Egress.Benchmarks.Benchmark;

public unsafe class MetricStoreBenchmarks
{
    private LatestMetricStore _store = null!;
    private MetricSnapshotFrame* _writeFrame;
    private MetricSnapshotFrame* _readDest;

    [GlobalSetup]
    public void Setup()
    {
        _store = new LatestMetricStore();

        _writeFrame = (MetricSnapshotFrame*)
            NativeMemory.AlignedAlloc((nuint)sizeof(MetricSnapshotFrame), 64);
        _readDest = (MetricSnapshotFrame*)
            NativeMemory.AlignedAlloc((nuint)sizeof(MetricSnapshotFrame), 64);

        _writeFrame->MetricTypeId = 0x0100;
        _writeFrame->TimestampNs = 1_000_000_000;
        _writeFrame->PayloadSize = 32;

        *(ulong*)_writeFrame->GetPayloadPtr() = 0x1122334455667788UL;

        // Seed initial buffer
        _store.UpdateBatch(_writeFrame, 1);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _store.Dispose();
        NativeMemory.AlignedFree(_writeFrame);
        NativeMemory.AlignedFree(_readDest);
    }

    [Benchmark(Description = "MetricStore: TryReadMetricRaw (Lock-Free Monotonic Read)")]
    public bool Bench_TryReadMetric()
    {
        return _store.TryReadMetric(0x0100, _readDest);
    }

    [Benchmark(Description = "MetricStore: UpdateBatchRaw (Double-Buffered Write + Barrier)")]
    public void Bench_UpdateBatch()
    {
        _store.UpdateBatch(_writeFrame, 1);
    }
}
