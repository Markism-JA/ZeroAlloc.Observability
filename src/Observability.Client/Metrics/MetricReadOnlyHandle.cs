using System.Runtime.CompilerServices;

namespace Observability.Client.Metrics;

/// <summary>
/// Lightweight, zero-allocation read-only probe for sampling unmanaged metrics via Seqlock.
/// Thread-safe for any number of concurrent readers. Does not grant write privileges.
/// </summary>
/// <typeparam name="T">Unmanaged metric value type satisfying IClientMetric (&lt;= 64 bytes).</typeparam>
[method: MethodImpl(MethodImplOptions.AggressiveInlining)]
public readonly unsafe struct MetricReadOnlyHandle<T>(MetricSnapshotSlot* slot)
    : IEquatable<MetricReadOnlyHandle<T>>
    where T : unmanaged, IClientMetric
{
    private readonly MetricSnapshotSlot* _slot = slot;

    /// <summary>
    /// Indicates whether the probe points to an active memory slot.
    /// </summary>
    public bool IsBound
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _slot != null;
    }

    /// <summary>
    /// Logical client/node session ID associated with this slot.
    /// </summary>
    public ushort ClientId
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _slot != null ? _slot->ClientId : (ushort)0;
    }

    /// <summary>
    /// Execution lane ID (0 = Sim, 1 = Net, 0xFF = OutOfBand).
    /// </summary>
    public byte HighwayId
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _slot != null ? _slot->HighwayId : (byte)0;
    }

    /// <summary>
    /// Performs an optimistic, lock-free Seqlock read.
    /// Returns true if a consistent snapshot was copied; false if a writer was actively mutating
    /// or if the slot is inactive/unbound.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TrySample(out T snapshot, int maxRetries = 16)
    {
        if (_slot == null)
        {
            snapshot = default;
            return false;
        }

        return _slot->TryRead(out snapshot, maxRetries);
    }

    /// <summary>
    /// Reads the latest metadata associated with the slot's control plane.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MetricSlotMetadata GetMetadata()
    {
        if (_slot == null)
            return default;
        return _slot->GetMetadata();
    }

    #region Equality & HashCode

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Equals(MetricReadOnlyHandle<T> other) => _slot == other._slot;

    public override bool Equals(object? obj) =>
        obj is MetricReadOnlyHandle<T> other && Equals(other);

    public override int GetHashCode() => unchecked((int)(long)_slot);

    public static bool operator ==(MetricReadOnlyHandle<T> left, MetricReadOnlyHandle<T> right) =>
        left.Equals(right);

    public static bool operator !=(MetricReadOnlyHandle<T> left, MetricReadOnlyHandle<T> right) =>
        !left.Equals(right);

    #endregion
}
