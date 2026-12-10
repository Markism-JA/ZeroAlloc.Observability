using System.Runtime.InteropServices;

namespace Observability.Runtime.Egress.Drivers;

/// <summary>
/// Registration slot for an active or idle egress driver (64-byte cache-aligned).
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = Size)]
public unsafe struct EgressDriverSlot
{
    public const int Size = 64;

    /// <summary>
    /// Logical driver index (0..63).
    /// </summary>
    [FieldOffset(0)]
    public uint DriverId;

    [FieldOffset(4)]
    public ushort ConsecutiveFailures;

    [FieldOffset(6)]
    public ushort TotalFailures;

    /// <summary>
    /// Precomputed bitmask.
    /// </summary>
    [FieldOffset(8)]
    public ulong TargetMask;

    /// <summary>
    /// Opaque pointer to driver unmanaged state.
    /// </summary>
    [FieldOffset(16)]
    public void* Context;

    /// <summary>
    /// Function pointer dispatch table (40 bytes: offsets 24..63).
    /// </summary>
    [FieldOffset(24)]
    public EgressDriverVTable VTable;
}
