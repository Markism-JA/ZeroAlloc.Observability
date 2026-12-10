using System.Runtime.CompilerServices;

namespace Observability.Probe.Primitives.Metric;

/// <summary>
/// Stack-allocated RAII scope for single-writer Seqlock transactions.
/// </summary>
/// <remarks>
/// Automatically handles sequence invalidation, barriers, timestamping, and release on disposal.
/// </remarks>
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

        // Mark Odd
        Volatile.Write(ref slot->Sequence, _startSequence + 1);

        Thread.MemoryBarrier();

        slot->LastUpdatedNs = timestampNs;
    }

    /// <summary>
    /// Direct mutable reference to the 64-byte payload residing on Cache Line 1.
    /// </summary>
    public ref T Value
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref Unsafe.AsRef<T>((byte*)_slot + MetricSnapshotSlot.HeaderSize);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Dispose()
    {
        if (_slot != null)
        {
            // Guarantees payload writes commit before the sequence becomes Even
            Thread.MemoryBarrier();

            // Mark Even
            Volatile.Write(ref _slot->Sequence, _startSequence + 2);
        }
    }
}
