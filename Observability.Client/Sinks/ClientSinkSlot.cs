using System.Runtime.InteropServices;

namespace Observability.Client.Sinks;

/// <summary>
/// Registration slot for an active client sink driver (64-byte cache-line aligned).
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = Size)]
public unsafe struct ClientSinkSlot
{
    public const int Size = 64;

    [FieldOffset(0)]
    public uint SinkId;

    [FieldOffset(4)]
    public ushort ConsecutiveFailures;

    [FieldOffset(6)]
    public ushort TotalFailures;

    [FieldOffset(8)]
    public ulong TargetMask;

    [FieldOffset(16)]
    public void* Context;

    [FieldOffset(24)]
    public ClientSinkVTable VTable; // 32 bytes (4 pointers @ 8B = offsets 24..55)
    // 8 bytes padding out to 64 bytes
}
