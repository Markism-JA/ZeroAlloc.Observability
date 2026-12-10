using System.Runtime.CompilerServices;
using Memory.Allocators;
using Observability.Client.Events;

namespace Observability.Client.Sinks;

public sealed unsafe class ClientSinkRegistry : IDisposable
{
    public const int MaxSinkCeiling = 32;
    public const uint MaxConsecutiveFailuresBeforeEviction = 5;
    private const int SlabAlignment = 64;

    private readonly int _capacity;
    private readonly ClientSinkSlot* _slots;
    private static readonly byte[] DeBruijn64Table =
    [
        0,
        1,
        2,
        53,
        3,
        7,
        54,
        27,
        4,
        25,
        41,
        8,
        34,
        55,
        48,
        28,
        62,
        5,
        26,
        20,
        42,
        39,
        23,
        9,
        35,
        31,
        56,
        18,
        49,
        46,
        29,
        11,
        63,
        52,
        6,
        24,
        40,
        33,
        47,
        19,
        38,
        22,
        30,
        17,
        45,
        10,
        51,
        32,
        37,
        21,
        16,
        44,
        50,
        36,
        15,
        43,
        14,
        13,
        12,
        60,
        59,
        58,
        57,
        61,
    ];
    private readonly object _lifecycleLock = new();

    private long _activeMask;
    private long _drainEpoch;
    private int _activeSweepers;
    private bool _isRunning;
    private bool _isDisposed;

    public ulong ActiveMask => (ulong)Volatile.Read(ref _activeMask);
    public bool IsRunning => Volatile.Read(ref _isRunning);

    public ClientSinkRegistry(int maxSinks = 8)
    {
        if (maxSinks is <= 0 or > MaxSinkCeiling)
            throw new ArgumentOutOfRangeException(
                nameof(maxSinks),
                maxSinks,
                $"Capacity must be 1..{MaxSinkCeiling}."
            );

        _capacity = maxSinks;
        int slotBytes = MaxSinkCeiling * sizeof(ClientSinkSlot);

        _slots = (ClientSinkSlot*)HeapAllocator.Allocate(slotBytes, SlabAlignment);
        if (_slots == null)
            throw new OutOfMemoryException(
                "Failed to allocate native memory for ClientSinkRegistry slots."
            );

        new Span<byte>(_slots, slotBytes).Clear();

        _activeMask = 0;
    }

    public uint RegisterSink(void* context, in ClientSinkVTable vTable)
    {
        if (_isDisposed)
            ThrowDisposed();

        lock (_lifecycleLock)
        {
            ulong current = (ulong)Volatile.Read(ref _activeMask);
            ulong available = ~current;

            int sinkId = TrailingZeroCount(available);
            if (sinkId >= _capacity)
                throw new InvalidOperationException(
                    $"Registry reached capacity of {_capacity} sinks."
                );

            ClientSinkSlot* slot = _slots + sinkId;
            slot->SinkId = (uint)sinkId;
            slot->TargetMask = 1UL << sinkId;
            slot->Context = context;
            slot->VTable = vTable;
            slot->ConsecutiveFailures = 0;
            slot->TotalFailures = 0;

            if (_isRunning && slot->VTable.Start != null)
            {
                int status = slot->VTable.Start(slot->Context);
                if (status != ClientSinkVTable.Success)
                    HandleSinkFault(slot, status);
            }

            Thread.MemoryBarrier();
            Volatile.Write(ref _activeMask, (long)(current | (1UL << sinkId)));
            return (uint)sinkId;
        }
    }

    public void UnregisterSink(uint sinkId)
    {
        if (sinkId >= (uint)_capacity)
            return;

        lock (_lifecycleLock)
        {
            ulong mask = 1UL << (int)sinkId;
            ulong current = (ulong)Volatile.Read(ref _activeMask);
            if ((current & mask) == 0)
                return;

            // Instantly revoke visibility from the dispatch loop
            Volatile.Write(ref _activeMask, (long)(current & ~mask));

            // Wait for active sweeper passes to drain
            DrainSweepers();

            ClientSinkSlot* slot = _slots + sinkId;

            // Stop driver worker if running
            if (_isRunning && slot->VTable.Stop != null)
                slot->VTable.Stop(slot->Context);

            // Wipe slot descriptor
            slot->Context = null;
            slot->VTable = default;
            slot->ConsecutiveFailures = 0;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void EnterSweeper() => Interlocked.Increment(ref _activeSweepers);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ExitSweeper() => Interlocked.Decrement(ref _activeSweepers);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AdvanceEpoch() => Interlocked.Increment(ref _drainEpoch);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void BroadcastFrame(ClientEventWireHeader* header, byte* payload, int payloadLength)
    {
        ulong targets = (ulong)Volatile.Read(ref _activeMask);
        while (targets != 0)
        {
            int index = TrailingZeroCount(targets);
            ClientSinkSlot* slot = _slots + index;

            if (slot->VTable.PushFrame != null)
            {
                int status = slot->VTable.PushFrame(slot->Context, header, payload, payloadLength);
                if (status != ClientSinkVTable.Success)
                    HandleSinkFault(slot, status);
                else
                    slot->ConsecutiveFailures = 0;
            }

            targets &= targets - 1;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void FlushAll()
    {
        ulong targets = (ulong)Volatile.Read(ref _activeMask);
        while (targets != 0)
        {
            int index = TrailingZeroCount(targets);
            ClientSinkSlot* slot = _slots + index;

            if (slot->VTable.Flush != null)
            {
                int status = slot->VTable.Flush(slot->Context);
                if (status != ClientSinkVTable.Success)
                    HandleSinkFault(slot, status);
                else
                    slot->ConsecutiveFailures = 0;
            }

            targets &= targets - 1;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void HandleSinkFault(ClientSinkSlot* slot, int errorCode)
    {
        slot->ConsecutiveFailures++;
        slot->TotalFailures++;

        if (slot->ConsecutiveFailures >= MaxConsecutiveFailuresBeforeEviction)
        {
            ulong mask = 1UL << (int)slot->SinkId;
            long current;
            long next;
            do
            {
                current = Volatile.Read(ref _activeMask);
                next = (long)((ulong)current & ~mask);
            } while (Interlocked.CompareExchange(ref _activeMask, next, current) != current);
        }
    }

    private void DrainSweepers()
    {
        if (Volatile.Read(ref _activeSweepers) > 0)
        {
            long waitEpoch = Volatile.Read(ref _drainEpoch) + 2;
            SpinWait spinner = default;
            while (
                Volatile.Read(ref _activeSweepers) > 0 && Volatile.Read(ref _drainEpoch) < waitEpoch
            )
            {
                spinner.SpinOnce();
            }
        }
    }

    public void StartAll()
    {
        lock (_lifecycleLock)
        {
            Volatile.Write(ref _isRunning, true);
            ulong targets = (ulong)Volatile.Read(ref _activeMask);
            while (targets != 0)
            {
                int index = TrailingZeroCount(targets);
                ClientSinkSlot* slot = _slots + index;
                if (slot->VTable.Start != null)
                {
                    int status = slot->VTable.Start(slot->Context);
                    if (status != ClientSinkVTable.Success)
                        HandleSinkFault(slot, status);
                }
                targets &= targets - 1;
            }
        }
    }

    public void StopAll()
    {
        lock (_lifecycleLock)
        {
            Volatile.Write(ref _isRunning, false);
            ulong targets = (ulong)Volatile.Read(ref _activeMask);
            while (targets != 0)
            {
                int index = TrailingZeroCount(targets);
                ClientSinkSlot* slot = _slots + index;
                if (slot->VTable.Stop != null)
                    slot->VTable.Stop(slot->Context);
                targets &= targets - 1;
            }
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
            return;

        _isDisposed = true;
        StopAll();
        Volatile.Write(ref _activeMask, 0L);
        DrainSweepers();

        if (_slots != null)
            HeapAllocator.Free(_slots);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int TrailingZeroCount(ulong value)
    {
        if (value == 0)
            return 64;
        unchecked
        {
            ulong lowestBit = value & (~value + 1UL);
            return DeBruijn64Table[(int)((lowestBit * 0x022FDD63CC95386DUL) >> 58)];
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowDisposed()
    {
        throw new ObjectDisposedException(nameof(ClientSinkRegistry));
    }
}
