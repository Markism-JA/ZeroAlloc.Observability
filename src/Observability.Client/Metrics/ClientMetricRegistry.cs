using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Memory.Allocators;

namespace Observability.Client.Metrics;

/// <summary>
/// Pre-allocated, zero-fragmentation slot registry for client metric lifecycles.
/// Employs an ABA-safe, intrusive lock-free Treiber stack-free-list.
/// </summary>
public sealed unsafe class ClientMetricRegistry : IDisposable
{
    private const int _cacheLineSize = 64;
    private const int _nullIndex = -1;
    private const int _versionShift = 32;

    private readonly int _capacity;
    private readonly MetricSnapshotSlot* _slots;
    private readonly int* _nextFreeIndices;

    // 64-bit tagged pointer: [High 32 bits: Version Tag | Low 32 bits: Slot Index]
    private long _taggedHead;

    private int _highWaterMark;
    private int _activeSlots;
    private int _isDisposed;

    public MetricSnapshotSlot* BasePointer => _slots;
    public int HighWaterMark => Volatile.Read(ref _highWaterMark);
    public int ActiveSlots => Volatile.Read(ref _activeSlots);
    public int Capacity => _capacity;

    public ClientMetricRegistry(int capacity = 64)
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

        _slots = (MetricSnapshotSlot*)HeapAllocator.Allocate(totalSlotBytes, _cacheLineSize);
        _nextFreeIndices = (int*)HeapAllocator.Allocate(totalIndexBytes, _cacheLineSize);

        if (_slots == null || _nextFreeIndices == null)
        {
            Dispose();
            throw new OutOfMemoryException(
                $"Failed to allocate {totalSlotBytes + totalIndexBytes} bytes via HeapAllocator."
            );
        }

        ClearMemory((byte*)_slots, totalSlotBytes);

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
    }

    #region Leasing

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MetricSnapshotSlot* LeaseSlot<T>(
        uint metricTypeId,
        ushort nodeId = 0,
        byte highwayId = 0
    )
        where T : unmanaged, IClientMetric
    {
        return LeaseSlot(
            metricTypeId: metricTypeId,
            nodeId: nodeId,
            highwayId: highwayId,
            payloadSize: (byte)sizeof(T)
        );
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MetricHandle LeaseSlotHandle<T>(uint metricTypeId, ushort nodeId = 0, byte highwayId = 0)
        where T : unmanaged, IClientMetric
    {
        MetricSnapshotSlot* slot = LeaseSlot<T>(metricTypeId, nodeId, highwayId);
        return new MetricHandle(this, slot);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MetricSnapshotSlot* LeaseSlot(
        uint metricTypeId,
        ushort nodeId = 0,
        byte highwayId = 0,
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
            return null;
        }

        Interlocked.Increment(ref _activeSlots);

        MetricSnapshotSlot* slot = _slots + index;
        slot->MetricTypeId = metricTypeId;
        slot->ClientId = nodeId;
        slot->HighwayId = highwayId;
        slot->PayloadSize = payloadSize;
        slot->LastUpdatedNs = MetricSnapshotSlot.GetTimestampNs();

        ClearMemory(slot->GetPayloadPtr(), MetricSnapshotSlot.PayloadCapacity);

        // Sequence starts at 2 (even, consistent)
        Volatile.Write(ref slot->Sequence, 2);

        Thread.MemoryBarrier();
        slot->Flags = (byte)MetricSlotFlags.Active;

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

    #endregion

    #region Reclamation

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryMarkForReclamation(int slotIndex)
    {
        if ((uint)slotIndex >= (uint)_capacity)
            return false;

        MetricSnapshotSlot* slot = _slots + slotIndex;

        Thread.MemoryBarrier();
        if (slot->Flags != (byte)MetricSlotFlags.Active)
            return false;

        slot->Flags = (byte)MetricSlotFlags.Draining;
        Thread.MemoryBarrier();
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void FinalizeReclamation(int slotIndex)
    {
        if ((uint)slotIndex >= (uint)_capacity)
            return;

        MetricSnapshotSlot* slot = _slots + slotIndex;

        Thread.MemoryBarrier();
        if (slot->Flags != (byte)MetricSlotFlags.Draining)
            return;

        slot->Flags = (byte)MetricSlotFlags.Inactive;
        Thread.MemoryBarrier();

        Interlocked.Decrement(ref _activeSlots);

        Volatile.Write(ref slot->Sequence, 0);
        ClearMemory(slot->GetPayloadPtr(), MetricSnapshotSlot.PayloadCapacity);

        PushIndex(slotIndex);
    }

    #endregion

    #region Reader Helper

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryReadMetric<T>(int slotIndex, out T snapshot)
        where T : unmanaged
    {
        if ((uint)slotIndex >= (uint)_capacity)
        {
            snapshot = default;
            return false;
        }

        return (_slots + slotIndex)->TryRead(out snapshot);
    }

    #endregion

    #region ABA-Safe Treiber Stack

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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int PopIndex()
    {
        SpinWait spinner = default;
        while (true)
        {
            long currentTaggedHead = Volatile.Read(ref _taggedHead);
            UnpackTaggedHead(currentTaggedHead, out uint version, out int headIndex);

            if (headIndex == _nullIndex)
                return -1;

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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void PushIndex(int index)
    {
        SpinWait spinner = default;
        while (true)
        {
            long currentTaggedHead = Volatile.Read(ref _taggedHead);
            UnpackTaggedHead(currentTaggedHead, out uint version, out int oldHeadIndex);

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
    private static long PackTaggedHead(uint version, int index) =>
        ((long)version << _versionShift) | (uint)index;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void UnpackTaggedHead(long taggedHead, out uint version, out int index)
    {
        version = (uint)((ulong)taggedHead >> _versionShift);
        index = (int)(uint)taggedHead;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ClearMemory(byte* destination, int byteCount)
    {
        int blocks = byteCount / sizeof(ulong);
        ulong* pLong = (ulong*)destination;
        for (int i = 0; i < blocks; i++)
        {
            pLong[i] = 0;
        }

        int remainder = byteCount % sizeof(ulong);
        byte* pRemainder = destination + (blocks * sizeof(ulong));
        for (int i = 0; i < remainder; i++)
        {
            pRemainder[i] = 0;
        }
    }

    #endregion

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) == 0)
        {
            if (_slots != null)
                HeapAllocator.Free(_slots);

            if (_nextFreeIndices != null)
                HeapAllocator.Free(_nextFreeIndices);
        }
    }
}
