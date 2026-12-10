using System.Runtime.CompilerServices;
using Observability.Core.Egress;
using Observability.Core.Egress.Attributes;

namespace Observability.Runtime.Egress.Drivers;

public readonly unsafe struct DriverMetricWriter
{
    private readonly EgressDriverMetrics* _metrics;

    public DriverMetricWriter(EgressDriverMetrics* metrics, ushort driverTypeId)
    {
        _metrics = metrics;
        if (_metrics != null)
        {
            _metrics->DriverTypeId = driverTypeId;
        }
    }

    public bool IsBound => _metrics != null;
    public EgressDriverMetrics* Pointer => _metrics;

    // --- Core 1: Seqlock writer for batch dispatch ---

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void CommitBatch(int itemCount, int byteCount, long elapsedTicks)
    {
        if (_metrics == null)
            return;

        Volatile.Write(ref _metrics->Version, _metrics->Version + 1);
        _metrics->BatchesProcessed++;
        _metrics->ItemsProcessed += (ulong)itemCount;
        _metrics->BytesEgressed += (ulong)byteCount;
        _metrics->LastTransitDurationTicks = elapsedTicks;
        Volatile.Write(ref _metrics->Version, _metrics->Version + 1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SeqlockIncrementSlot(DriverCustomSlotIndex slot, ulong count = 1)
    {
        if (_metrics == null)
            return;

        Volatile.Write(ref _metrics->Version, _metrics->Version + 1);
        switch (slot)
        {
            case DriverCustomSlotIndex.Custom0:
                _metrics->Custom0 += count;
                break;
            case DriverCustomSlotIndex.Custom1:
                _metrics->Custom1 += count;
                break;
            case DriverCustomSlotIndex.Custom2:
                _metrics->Custom2 += count;
                break;
        }
        Volatile.Write(ref _metrics->Version, _metrics->Version + 1);
    }

    // --- Core 2: Independent lock-free atomic writer (does NOT touch Seqlock Version) ---

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AtomicIncrementSlot(DriverCustomSlotIndex slot, ulong count = 1)
    {
        if (_metrics == null)
            return;

        switch (slot)
        {
            case DriverCustomSlotIndex.Custom0:
                Interlocked.Add(ref Unsafe.As<ulong, long>(ref _metrics->Custom0), (long)count);
                break;
            case DriverCustomSlotIndex.Custom1:
                Interlocked.Add(ref Unsafe.As<ulong, long>(ref _metrics->Custom1), (long)count);
                break;
            case DriverCustomSlotIndex.Custom2:
                Interlocked.Add(ref Unsafe.As<ulong, long>(ref _metrics->Custom2), (long)count);
                break;
        }
    }
}
