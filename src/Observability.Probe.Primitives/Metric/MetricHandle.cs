using System.Runtime.CompilerServices;

namespace Observability.Probe.Primitives.Metric;

/// <summary>
/// RAII ownership handle for an ephemeral Seqlock metric slot.
/// Initiates cooperative reclamation (Active -> Draining) on disposal.
/// </summary>
[method: MethodImpl(MethodImplOptions.AggressiveInlining)]
public readonly unsafe struct MetricHandle(
    LeasedMetricSlotRegistry? registry,
    MetricSnapshotSlot* slot
) : IDisposable, IEquatable<MetricHandle>
{
    private readonly LeasedMetricSlotRegistry? _registry = registry;
    private readonly MetricSnapshotSlot* _slot = slot;

    /// <summary>
    /// Gets whether this handle is actively bound to an allocated metric slot.
    /// Safely returns false by default(MetricHandle).
    /// </summary>
    public bool IsValid
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _slot != null && _registry != null;
    }

    /// <summary>
    /// Gets the direct pointer to the unmanaged 128-byte Seqlock slot.
    /// </summary>
    public MetricSnapshotSlot* Slot
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _slot;
    }

    /// <summary>
    /// Computes the zero-based slab index from the base pointer.
    /// </summary>
    public int SlotIndex
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (_slot != null && _registry != null) ? (int)(_slot - _registry.BasePointer) : -1;
    }

    /// <summary>
    /// Implicit conversion directly to a raw pointer so it plugs seamlessly into slot->Write() or pointer calls.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator MetricSnapshotSlot*(MetricHandle handle) => handle._slot;

    /// <summary>
    /// Atomically writes a typed metric snapshot into Cache Line 1 of the leased Seqlock slot with an explicit timestamp.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Write<T>(in T value, long timestampNs)
        where T : unmanaged
    {
        if (_slot != null)
        {
            MetricSnapshotSlot.Write(_slot, in value, timestampNs);
        }
    }

    /// <summary>
    /// Atomically writes a typed metric snapshot into Cache Line 1 of the leased Seqlock slot using current TSC timestamp.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Write<T>(in T value)
        where T : unmanaged
    {
        if (_slot != null)
        {
            MetricSnapshotSlot.Write(_slot, in value, Platform.Time.NativeTsc.NowNs());
        }
    }

    /// <summary>
    /// Cooperatively marks the slot for reclamation (Active -> Draining).
    /// Completely safe against default handles, copies, and repeated invocations.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Dispose()
    {
        if (_slot != null && _registry != null)
        {
            int idx = (int)(_slot - _registry.BasePointer);
            _registry.TryMarkForReclamation(idx);
        }
    }

    #region Equality & Operators

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Equals(MetricHandle other) => _slot == other._slot && _registry == other._registry;

    public override bool Equals(object? obj) => obj is MetricHandle other && Equals(other);

    public override int GetHashCode() => unchecked((int)(long)_slot);

    public static bool operator ==(MetricHandle left, MetricHandle right) => left.Equals(right);

    public static bool operator !=(MetricHandle left, MetricHandle right) => !left.Equals(right);

    #endregion
}
