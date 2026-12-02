using System.Runtime.CompilerServices;

namespace Observability.Runtime.Egress;

public static class EgressRouteMask
{
    /// <summary>
    /// Broadcasts to all registered and active egress drivers (all 64 bits enabled).
    /// </summary>
    public const ulong All = ulong.MaxValue;

    /// <summary>
    /// Drops the batch (no drivers targeted).
    /// </summary>
    public const ulong None = 0UL;

    /// <summary>
    /// Well-known reserved slot for the system Shared Memory store driver (Slot 0).
    /// </summary>
    public const byte SharedMemoryDriverSlot = 0;
    public const ulong SharedMemory = 1UL << SharedMemoryDriverSlot;

    /// <summary>
    /// Computes the route bitmask for a specific driver slot (0..63).
    /// Returns <see cref="None"/> (0) if the slot index is invalid.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong ForDriver(int driverSlot) =>
        (uint)driverSlot < 64 ? (1UL << driverSlot) : None;
}
