using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Observability.Drivers.Egress.ClickHouse;

[StructLayout(LayoutKind.Explicit, Size = 64)]
public unsafe struct PartitionSlab
{
    public const int HeadroomBytes = ClickHouseHttpConstants.MaxHeaderScratchBytes;

    [FieldOffset(0)]
    public byte* BasePointer;

    [FieldOffset(8)]
    public byte* WriteCursor;

    [FieldOffset(16)]
    public byte* PathUtf8;

    [FieldOffset(24)]
    public int PathLength;

    [FieldOffset(28)]
    public int CapacityBytes;

    [FieldOffset(32)]
    public int BytesWritten;

    [FieldOffset(36)]
    public int RowCount;

    [FieldOffset(40)]
    public long LastFlushTimestamp;

    public readonly bool HasData
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => BytesWritten > 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Reset(long now)
    {
        WriteCursor = BasePointer + HeadroomBytes;
        BytesWritten = 0;
        RowCount = 0;
        LastFlushTimestamp = now;
    }
}
