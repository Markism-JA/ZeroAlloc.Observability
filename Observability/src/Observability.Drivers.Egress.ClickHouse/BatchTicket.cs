using System.Runtime.InteropServices;

namespace Observability.Drivers.Egress.ClickHouse;

[StructLayout(LayoutKind.Explicit, Size = 32)]
public readonly unsafe struct BatchTicket(
    PartitionSlab* slab,
    byte* pathUtf8,
    int pathLength,
    int payloadBytes,
    int itemCount
)
{
    [FieldOffset(0)]
    public readonly PartitionSlab* Slab = slab;

    [FieldOffset(8)]
    public readonly byte* PathUtf8 = pathUtf8;

    [FieldOffset(16)]
    public readonly int PathLength = pathLength;

    [FieldOffset(20)]
    public readonly int PayloadBytes = payloadBytes;

    [FieldOffset(24)]
    public readonly int ItemCount = itemCount;

    [FieldOffset(28)]
    private readonly int _padding = 0;
}
