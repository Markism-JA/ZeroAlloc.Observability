using System.Runtime.CompilerServices;

namespace Observability.Client.Metrics;

/// <summary>
/// RAII ownership handle for an ephemeral Seqlock metric slot.
/// Automatically initiates cooperative reclamation (Active -> Draining) on disposal.
/// </summary>
[method: MethodImpl(MethodImplOptions.AggressiveInlining)]
public unsafe struct MetricHandle(ClientMetricRegistry? registry, MetricSnapshotSlot* slot)
    : IDisposable,
        IEquatable<MetricHandle>
{
    private ClientMetricRegistry? _registry = registry;
    private MetricSnapshotSlot* _slot = slot;
    private readonly int _slotIndex =
        (slot != null && registry != null) ? (int)(slot - registry.BasePointer) : -1;

    public bool IsValid
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _slot != null && _registry != null;
    }

    public MetricSnapshotSlot* Slot
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _slot;
    }

    public int SlotIndex
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (_slot != null && _registry != null) ? (int)(_slot - _registry.BasePointer) : -1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator MetricSnapshotSlot*(MetricHandle handle) => handle._slot;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Dispose()
    {
        MetricSnapshotSlot* s = _slot;
        ClientMetricRegistry? r = _registry;
        _slot = null;
        _registry = null;

        if (s != null && r != null && _slotIndex >= 0)
        {
            r.TryMarkForReclamation(_slotIndex);
        }
    }

    /// <summary>
    /// Creates a typed, read-only sampling probe bound to this slot.
    /// </summary>
    public MetricReadOnlyHandle<T> AsReadOnlyHandle<T>()
        where T : unmanaged, IClientMetric => new(_slot);

    #region Equality

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Equals(MetricHandle other) => _slot == other._slot && _registry == other._registry;

    public override bool Equals(object? obj) => obj is MetricHandle other && Equals(other);

    public override int GetHashCode() => unchecked((int)(long)_slot);

    public static bool operator ==(MetricHandle left, MetricHandle right) => left.Equals(right);

    public static bool operator !=(MetricHandle left, MetricHandle right) => !left.Equals(right);

    #endregion
}
