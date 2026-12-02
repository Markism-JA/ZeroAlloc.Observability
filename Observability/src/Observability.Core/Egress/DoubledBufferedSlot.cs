using System.Runtime.InteropServices;
using Observability.Core.Metrics;

namespace Observability.Core.Egress;

/// <summary>
/// 192-byte cache-aligned storage slot providing lock-free, zero-copy,
/// seqlock-guarded double-buffered publication for an individual MetricTypeId.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 192)]
public unsafe struct DoubleBufferedSlot
{
    public const int Size = 192;

    /// <summary>
    /// Active published buffer indicator:
    /// -1 = Unoccupied / Never written
    ///  0 = BufferA is published and active for readers
    ///  1 = BufferB is published and active for readers
    /// </summary>
    [FieldOffset(0)]
    public int ActiveIndex;

    /// <summary>
    /// Monotonically increasing seqlock counter:
    /// Odd  = Write in progress to inactive buffer
    /// Even = Published and quiescent
    /// </summary>
    [FieldOffset(4)]
    public int Sequence;

    /// <summary>
    /// Padding to maintain strict 16-byte alignment for BufferA.
    /// Offset: 8 to 15 (8 bytes).
    /// </summary>
    [FieldOffset(8)]
    public fixed byte PadA[8];

    /// <summary>
    /// Ping buffer A (80 bytes total: 16-byte header + 64-byte metric payload).
    /// Offset: 16 to 95.
    /// </summary>
    [FieldOffset(16)]
    public MetricSnapshotFrame BufferA;

    /// <summary>
    /// Padding between buffers to enforce 16-byte alignment on BufferB.
    /// Offset: 96 to 111.
    /// </summary>
    [FieldOffset(96)]
    public fixed byte PadB[16];

    /// <summary>
    /// Pong buffer B (80 bytes total: 16-byte header + 64-byte metric payload).
    /// Offset: 112 to 191.
    /// </summary>
    [FieldOffset(112)]
    public MetricSnapshotFrame BufferB;
}
