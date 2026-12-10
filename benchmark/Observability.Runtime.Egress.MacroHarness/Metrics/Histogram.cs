using System.Runtime.CompilerServices;

namespace Observability.Runtime.Egress.MacroHarness.Metrics;

public sealed class LatencyHistogram
{
    // Track up to 10,000,000 ns (10 ms) with 1 ns precision (~80 MB heap, zero allocations during run)
    private const int MaxTrackedNs = 10_000_000;
    private readonly long[] _buckets = new long[MaxTrackedNs + 1];
    private long _totalCount;
    private long _sumNs;
    private long _minNs = long.MaxValue;
    private long _maxNs;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Record(long ns)
    {
        if (ns < 0)
            ns = 0;
        if (ns > MaxTrackedNs)
            ns = MaxTrackedNs;

        _buckets[ns]++;
        _totalCount++;
        _sumNs += ns;

        if (ns < _minNs)
            _minNs = ns;
        if (ns > _maxNs)
            _maxNs = ns;
    }

    public void Reset()
    {
        Array.Clear(_buckets, 0, _buckets.Length);
        _totalCount = 0;
        _sumNs = 0;
        _minNs = long.MaxValue;
        _maxNs = 0;
    }

    public double Mean => _totalCount == 0 ? 0 : (double)_sumNs / _totalCount;
    public long Min => _minNs == long.MaxValue ? 0 : _minNs;
    public long Max => _maxNs;

    public long GetPercentile(double percentile)
    {
        if (_totalCount == 0)
            return 0;
        long target = (long)Math.Ceiling(percentile / 100.0 * _totalCount);
        long accumulated = 0;

        for (int i = 0; i < _buckets.Length; i++)
        {
            accumulated += _buckets[i];
            if (accumulated >= target)
                return i;
        }

        return MaxTrackedNs;
    }

    public void PrintSummary(string label)
    {
        Console.WriteLine($"\n--- [{label}] (Total Samples: {_totalCount:N0}) ---");
        Console.WriteLine($"  Min:     {Min, 8:N0} ns ({Min / 1_000.0, 6:F2} µs)");
        Console.WriteLine($"  Mean:    {Mean, 8:F1} ns ({Mean / 1_000.0, 6:F2} µs)");
        Console.WriteLine(
            $"  p50:     {GetPercentile(50), 8:N0} ns ({GetPercentile(50) / 1_000.0, 6:F2} µs)"
        );
        Console.WriteLine(
            $"  p90:     {GetPercentile(90), 8:N0} ns ({GetPercentile(90) / 1_000.0, 6:F2} µs)"
        );
        Console.WriteLine(
            $"  p99:     {GetPercentile(99), 8:N0} ns ({GetPercentile(99) / 1_000.0, 6:F2} µs)"
        );
        Console.WriteLine(
            $"  p99.9:   {GetPercentile(99.9), 8:N0} ns ({GetPercentile(99.9) / 1_000.0, 6:F2} µs)"
        );
        Console.WriteLine($"  Max:     {Max, 8:N0} ns ({Max / 1_000.0, 6:F2} µs)");
    }
}
