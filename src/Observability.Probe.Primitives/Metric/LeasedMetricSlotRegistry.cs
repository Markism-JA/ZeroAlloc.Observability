using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Memory.Layout;
using Observability.Core.Metrics;
using Observability.Probe.Primitives.Events.OutOfBand;
using Platform.Time;

namespace Observability.Probe.Primitives.Metric;

/// <summary>
/// Pre-allocated, zero-fragmentation slot registry for dynamic domain metric lifecycles.
/// Employs an ABA-safe, intrusive lock-free Treiber stack-free-list carved entirely from
/// a single contiguous <see cref="UnmanagedPage"/>. Pinned for the lifetime of the
/// process to eliminate dangling pointers.
/// </summary>
public sealed unsafe class LeasedMetricSlotRegistry : IDisposable
{
    private const int _cacheLineSize = 64;
    private const int _nullIndex = -1;
    private const int _versionShift = sizeof(uint) * 8; // 32 bits

    private readonly int _capacity;
    private UnmanagedPage _backingPage;
    private readonly MetricSnapshotSlot* _slots;

    // Intrusive next pointers for the lock-free free-list
    private readonly int* _nextFreeIndices;

    // 64-bit tagged pointer: [High 32 bits: Version Tag | Low 32 bits: Slot Index]
    private long _taggedHead;

    private int _highWaterMark;
    private int _activeSlots;
    private int _exhaustionLogged;
    private int _hasTelemetry;
    private int _isDisposed;

    private OutOfBandProbeContext? _oob;
    private ushort _nodeId;

    /// <summary>
    /// Gets the base pointer to the contiguous <see cref="Observability.Runtime.Probe.Primitives.MetricSnapshotSlot.SlotSize"/> slot slab.
    /// </summary>
    public MetricSnapshotSlot* BasePointer => _slots;

    /// <summary>
    /// Gets the current high-water mark for sequential aggregator sweeps.
    /// </summary>
    public int HighWaterMark => Volatile.Read(ref _highWaterMark);

    /// <summary>
    /// Gets the count of slots currently leased (Active or Draining).
    /// </summary>
    public int ActiveSlots => Volatile.Read(ref _activeSlots);

    /// <summary>
    /// Gets the total pre-allocated capacity of the registry.
    /// </summary>
    public int Capacity => _capacity;

    public LeasedMetricSlotRegistry(int capacity = 4096)
    {
        if (capacity <= 0 || (capacity & (capacity - 1)) != 0)
        {
            throw new ArgumentException(
                $"Capacity ({capacity}) must be a positive power of two.",
                nameof(capacity)
            );
        }

        _capacity = capacity;

        int totalSlotBytes = capacity * sizeof(MetricSnapshotSlot);
        int totalIndexBytes = capacity * sizeof(int);
        int totalAllocationBytes = totalSlotBytes + totalIndexBytes + (_cacheLineSize * 2);

        _backingPage = new UnmanagedPage(totalAllocationBytes);
        _slots = (MetricSnapshotSlot*)
            _backingPage.Carve(totalSlotBytes, alignmentRequirements: _cacheLineSize);
        _nextFreeIndices = (int*)
            _backingPage.Carve(totalIndexBytes, alignmentRequirements: _cacheLineSize);

        // Zero out the entire slot slab so all payloads start completely clean
        Unsafe.InitBlockUnaligned(_slots, 0, (uint)totalSlotBytes);

        // Chain free slots together: 0 -> 1 -> 2 -> ... -> (capacity - 1) -> NullIndex
        for (int i = 0; i < capacity - 1; i++)
        {
            _nextFreeIndices[i] = i + 1;
            _slots[i].Flags = (byte)MetricSlotFlags.Inactive;
            _slots[i].Sequence = 0;
        }

        _nextFreeIndices[capacity - 1] = _nullIndex;
        _slots[capacity - 1].Flags = (byte)MetricSlotFlags.Inactive;
        _slots[capacity - 1].Sequence = 0;

        _taggedHead = PackTaggedHead(version: 0, index: 0);
        _highWaterMark = 0;
        _activeSlots = 0;
        _exhaustionLogged = 0;
        _hasTelemetry = 0;
    }

    /// <summary>
    /// Binds the out-of-band telemetry context used to report registry saturation events.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void BindTelemetry(in OutOfBandProbeContext oob, ushort nodeId)
    {
        _oob = oob;
        _nodeId = nodeId;
        Volatile.Write(ref _hasTelemetry, 1);
    }

    /// <summary>
    /// Type-safe, reflection-free slot lease for any metric struct generated with [TelemetryMetric].
    /// Resolves MetricTypeId and PayloadSize at compile time via static abstract interface members.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MetricSnapshotSlot* LeaseSlot<T>(ushort nodeId, byte highwayId = ProbeHighways.OutOfBand)
        where T : unmanaged, ITelemetryMetric
    {
        return LeaseSlot(
            metricTypeId: T.MetricTypeId,
            nodeId: nodeId,
            highwayId: highwayId,
            payloadSize: T.PayloadSize
        );
    }

    /// <summary>
    /// Type-safe RAII slot lease returning a <see cref="MetricHandle"/>. Automatically transitions
    /// the slot Active -> Draining upon disposal. Defaults to <see cref="ProbeHighways.OutOfBand"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MetricHandle LeaseSlotHandle<T>(ushort nodeId, byte highwayId = ProbeHighways.OutOfBand)
        where T : unmanaged, ITelemetryMetric
    {
        MetricSnapshotSlot* slot = LeaseSlot<T>(nodeId, highwayId);
        return new MetricHandle(this, slot);
    }

    /// <summary>
    /// Low-level primitive slot lease accepting explicit numerical parameters.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MetricSnapshotSlot* LeaseSlot(
        uint metricTypeId,
        ushort nodeId,
        byte highwayId = ProbeHighways.OutOfBand,
        byte payloadSize = MetricSnapshotSlot.PayloadCapacity
    )
    {
        if (payloadSize > MetricSnapshotSlot.PayloadCapacity)
        {
            ThrowPayloadOutOfRange(payloadSize);
        }

        int index = PopIndex();
        if (index < 0)
        {
            // Edge-triggered saturation event: emit once on initial transition to exhausted
            // Only emit if telemetry was explicitly bound to avoid NREs in isolated unit tests
            if (
                Volatile.Read(ref _hasTelemetry) != 0
                && Interlocked.CompareExchange(ref _exhaustionLogged, 1, 0) == 0
            )
            {
                _oob?.TryMetricRegistryExhausted(_nodeId, (uint)_capacity);
            }

            return null;
        }

        Interlocked.Increment(ref _activeSlots);

        MetricSnapshotSlot* slot = _slots + index;
        slot->MetricTypeId = metricTypeId;
        slot->NodeId = nodeId;
        slot->HighwayId = highwayId;
        slot->PayloadSize = payloadSize;
        slot->LastUpdatedNs = NativeTsc.NowNs();

        // Zero the 64-byte payload region before publishing Active flag
        Unsafe.InitBlockUnaligned(slot->GetPayloadPtr(), 0, MetricSnapshotSlot.PayloadCapacity);

        // Sequence starts at 2 (clean, even, initialized)
        Volatile.Write(ref slot->Sequence, 2);

        // Release barrier: ensure payload zeroes and metadata are committed before Active is visible
        Volatile.Write(ref slot->Flags, (byte)MetricSlotFlags.Active);

        UpdateHighWaterMark(index + 1);
        return slot;
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowPayloadOutOfRange(byte payloadSize)
    {
        throw new ArgumentOutOfRangeException(
            nameof(payloadSize),
            $"Payload size ({payloadSize}) exceeds maximum capacity ({MetricSnapshotSlot.PayloadCapacity})."
        );
    }

    /// <summary>
    /// Initiates cooperative reclamation. Thread-safe and idempotent.
    /// Returns true if this invocation transitioned the slot from Active to Draining.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryMarkForReclamation(int slotIndex)
    {
        if ((uint)slotIndex >= (uint)_capacity)
            return false;

        MetricSnapshotSlot* slot = _slots + slotIndex;

        // Atomically transition from Active -> Draining.
        // If it was already Draining or Inactive, the transition is a no-op.
        return Interlocked.CompareExchange(
                ref slot->Flags,
                (byte)MetricSlotFlags.Draining,
                (byte)MetricSlotFlags.Active
            ) == (byte)MetricSlotFlags.Active;
    }

    /// <summary>
    /// Finalizes cooperative reclamation. Must be invoked exclusively by the <see cref="Observability.Runtime.Probe.Daemon.ProbeAggregatorDaemon"/>
    /// after reading or abandoning the slot. Idempotent against concurrent calls.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void FinalizeReclamation(int slotIndex)
    {
        if ((uint)slotIndex >= (uint)_capacity)
            return;

        MetricSnapshotSlot* slot = _slots + slotIndex;

        // Only the thread that successfully transitions Draining -> Inactive recycles the index.
        byte prior = Interlocked.CompareExchange(
            ref slot->Flags,
            (byte)MetricSlotFlags.Inactive,
            (byte)MetricSlotFlags.Draining
        );

        if (prior != (byte)MetricSlotFlags.Draining)
            return;

        Interlocked.Decrement(ref _activeSlots);

        // Tombstone state & scrub payload
        Volatile.Write(ref slot->Sequence, 0);
        Unsafe.InitBlockUnaligned(slot->GetPayloadPtr(), 0, MetricSnapshotSlot.PayloadCapacity);

        // Return to the intrusive lock-free free-list
        PushIndex(slotIndex);

        // Reset exhaustion edge latch now that capacity has been restored
        Volatile.Write(ref _exhaustionLogged, 0);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void UpdateHighWaterMark(int candidateHwm)
    {
        int currentHwm = Volatile.Read(ref _highWaterMark);
        while (candidateHwm > currentHwm)
        {
            int witnessed = Interlocked.CompareExchange(
                ref _highWaterMark,
                candidateHwm,
                currentHwm
            );
            if (witnessed == currentHwm)
                break;
            currentHwm = witnessed;
        }
    }

    /// <summary>
    /// Lock-free ABA-safe stack pop.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int PopIndex()
    {
        SpinWait spinner = default;
        while (true)
        {
            long currentTaggedHead = Volatile.Read(ref _taggedHead);
            UnpackTaggedHead(currentTaggedHead, out uint version, out int headIndex);

            if (headIndex == _nullIndex)
                return -1; // Saturated

            // Synchronize read on link pointer
            int nextIndex = Volatile.Read(ref _nextFreeIndices[headIndex]);
            long nextTaggedHead = PackTaggedHead(version + 1, nextIndex);

            if (
                Interlocked.CompareExchange(ref _taggedHead, nextTaggedHead, currentTaggedHead)
                == currentTaggedHead
            )
            {
                return headIndex;
            }

            spinner.SpinOnce();
        }
    }

    /// <summary>
    /// Lock-free ABA-safe stack push.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void PushIndex(int index)
    {
        SpinWait spinner = default;
        while (true)
        {
            long currentTaggedHead = Volatile.Read(ref _taggedHead);
            UnpackTaggedHead(currentTaggedHead, out uint version, out int oldHeadIndex);

            // Establish link before CAS with release semantics
            Volatile.Write(ref _nextFreeIndices[index], oldHeadIndex);

            long nextTaggedHead = PackTaggedHead(version + 1, index);

            if (
                Interlocked.CompareExchange(ref _taggedHead, nextTaggedHead, currentTaggedHead)
                == currentTaggedHead
            )
            {
                return;
            }

            spinner.SpinOnce();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long PackTaggedHead(uint version, int index)
    {
        return ((long)version << _versionShift) | (uint)index;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void UnpackTaggedHead(long taggedHead, out uint version, out int index)
    {
        version = (uint)((ulong)taggedHead >> _versionShift);
        index = (int)(uint)taggedHead;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) == 0)
        {
            _backingPage.Dispose();
        }
    }
}
