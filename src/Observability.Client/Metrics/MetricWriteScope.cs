using System.Runtime.CompilerServices;

namespace Observability.Client.Metrics;

/// <summary>
/// Stack-allocated RAII scope for single-writer Seqlock transactions.
/// </summary>
public readonly unsafe ref struct MetricWriteScope<T>
    where T : unmanaged
{
    private readonly MetricSnapshotSlot* _slot;
    private readonly uint _startSequence;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal MetricWriteScope(MetricSnapshotSlot* slot, long timestampNs)
    {
        _slot = slot;
        _startSequence = Volatile.Read(ref slot->Sequence);

        // Sequence becomes ODD: Writer active
        Volatile.Write(ref slot->Sequence, _startSequence + 1);
        Thread.MemoryBarrier();

        slot->LastUpdatedNs = timestampNs;
    }

    /// <summary>
    /// Mutable reference directly to the 64-byte payload residing on Cache Line 1.
    /// </summary>
    public ref T Value
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref *(T*)((byte*)_slot + MetricSnapshotSlot.HeaderSize);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Dispose()
    {
        if (_slot != null)
        {
            Thread.MemoryBarrier();
            Volatile.Write(ref _slot->Sequence, _startSequence + 2);
        }
    }
}
