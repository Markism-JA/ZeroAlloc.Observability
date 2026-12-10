using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core.Control;

namespace Observability.Runtime.Control.Driver;

public unsafe class ControlDriverRegistry : IDisposable
{
    public const int MaxDrivers = 8;
    private const nuint _slabAlignment = 64;

    private readonly SlotEntry* _slots;
    private readonly Lock _lock = new();
    private bool _isDisposed;

    /// <summary>
    /// Returns the raw pointer to the aligned slot memory slab for fast dispatch.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public SlotEntry* DangerousGetSlotsPointer() => _slots;

    public ControlDriverRegistry()
    {
        nuint bytes = (nuint)(MaxDrivers * sizeof(SlotEntry));
        _slots = (SlotEntry*)NativeMemory.AlignedAlloc(bytes, _slabAlignment);
        NativeMemory.Clear(_slots, bytes);
    }

    public byte RegisterDriver(void* context, in ControlDriverVTable vTable)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);

        lock (_lock)
        {
            for (byte i = 0; i < MaxDrivers; i++)
            {
                SlotEntry* entry = _slots + i;
                if (entry->IsActive == 0)
                {
                    entry->Slot = new ControlDriverSlot(context, vTable);
                    entry->ConsecutiveFailures = 0;
                    Volatile.Write(ref entry->IsActive, 1);
                    return i;
                }
            }
            throw new InvalidOperationException($"Control registry full (max {MaxDrivers}).");
        }
    }

    public void RegisterReserved(byte driverId, void* context, in ControlDriverVTable vTable)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        if (driverId >= MaxDrivers)
            throw new ArgumentOutOfRangeException(nameof(driverId));

        lock (_lock)
        {
            SlotEntry* entry = _slots + driverId;
            if (entry->IsActive != 0)
                throw new InvalidOperationException($"Slot {driverId} already occupied.");

            entry->Slot = new ControlDriverSlot(context, vTable);
            entry->ConsecutiveFailures = 0;
            Volatile.Write(ref entry->IsActive, 1);
        }
    }

    public void Unregister(byte driverId)
    {
        if (driverId >= MaxDrivers)
            return;

        lock (_lock)
        {
            SlotEntry* entry = _slots + driverId;
            Volatile.Write(ref entry->IsActive, 0);
            entry->Slot = default;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ControlDriverSlot* GetSlot(byte driverId)
    {
        if (driverId >= MaxDrivers)
            return null;

        SlotEntry* entry = _slots + driverId;
        return Volatile.Read(ref entry->IsActive) == 1 ? &entry->Slot : null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void EmitAck(ReturnRoute route, in DiagnosticAckWireFrame ack)
    {
        if (route.DriverId >= MaxDrivers)
            return;

        SlotEntry* entry = _slots + route.DriverId;
        if (Volatile.Read(ref entry->IsActive) == 1)
        {
            entry->Slot.EmitAck(route.ClientToken, in ack);
        }
    }

    public void StartAll()
    {
        lock (_lock)
        {
            for (byte i = 0; i < MaxDrivers; i++)
            {
                SlotEntry* entry = _slots + i;
                if (entry->IsActive == 1)
                {
                    int result = entry->Slot.Start();
                    if (result != 0)
                    {
                        // Handle start failure / fault counter
                    }
                }
            }
        }
    }

    public void StopAll()
    {
        lock (_lock)
        {
            for (byte i = 0; i < MaxDrivers; i++)
            {
                SlotEntry* entry = _slots + i;
                if (entry->IsActive == 1)
                {
                    entry->Slot.Stop();
                }
            }
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
            return;
        _isDisposed = true;

        for (int i = 0; i < MaxDrivers; i++)
        {
            Volatile.Write(ref (_slots + i)->IsActive, 0);
        }

        NativeMemory.AlignedFree(_slots);
    }
}
