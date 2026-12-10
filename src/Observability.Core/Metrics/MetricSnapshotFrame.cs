using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Observability.Core.Metrics;

/// <summary>
/// Packed 80-byte, 16-byte aligned wire frame representation of a sampled Seqlock metric snapshot.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = FrameSize)]
public unsafe struct MetricSnapshotFrame
{
    public const int HeaderSize = 16;
    public const int MaxPayloadSize = 64;
    public const int FrameSize = HeaderSize + MaxPayloadSize;

    #region Header Metadata (Offsets 0–15)

    /// <summary>
    /// Monotonic or UTC nanosecond timestamp captured during Seqlock mutation.
    /// Offset: 0 (8 bytes, 8-byte aligned).
    /// </summary>
    [FieldOffset(0)]
    public long TimestampNs;

    /// <summary>
    /// 32-bit compile-time hashed metric identifier mapped to the static schema catalog.
    /// Offset: 8 (4 bytes, 4-byte aligned). Matches EventEnvelope.TemplateId 32-bit space.
    /// </summary>
    [FieldOffset(8)]
    public uint MetricTypeId;

    /// <summary>
    /// Origin cluster node address.
    /// Offset: 12 (2 bytes, 2-byte aligned).
    /// </summary>
    [FieldOffset(12)]
    public ushort NodeId;

    /// <summary>
    /// Origin execution lane ID (0–254) or 0xFF for nonworker threads.
    /// Offset: 14 (1 byte).
    /// </summary>
    [FieldOffset(14)]
    public byte HighwayId;

    /// <summary>
    /// Exact byte size of the payload struct written into the Payload region (must be &lt;= 64).
    /// Offset: 15 (1 byte).
    /// </summary>
    [FieldOffset(15)]
    public byte PayloadSize;

    #endregion

    #region Data Plane Payload (Offsets 16–79)

    /// <summary>
    /// Contiguous 64-byte unmanaged payload buffer.
    /// Starts at offset 16 (16-byte aligned) to guarantee safe native struct reinterpretation and hardware vectorization.
    /// </summary>
    [FieldOffset(HeaderSize)]
    public fixed byte Payload[MaxPayloadSize];

    #endregion

    #region Accessors

    /// <summary>
    /// Gets an unmanaged pointer directly to the 16-byte aligned payload buffer.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly byte* GetPayloadPtr()
    {
        return (byte*)Unsafe.AsPointer(ref Unsafe.AsRef(in this)) + HeaderSize;
    }

    /// <summary>
    /// Gets a typed readonly reference to the unmanaged payload struct residing at offset 16.
    /// </summary>
    /// <typeparam name="T">An unmanaged metric struct with size &lt;= 64 bytes.</typeparam>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly ref readonly T As<T>()
        where T : unmanaged
    {
#if DEBUG
        if (sizeof(T) > MaxPayloadSize)
        {
            ThrowPayloadTooLarge(typeof(T).Name, sizeof(T));
        }
#endif
        byte* payload = (byte*)Unsafe.AsPointer(ref Unsafe.AsRef(in this)) + HeaderSize;
        return ref Unsafe.AsRef<T>(payload);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowPayloadTooLarge(string typeName, int size)
    {
        throw new ArgumentOutOfRangeException(
            typeName,
            $"Metric struct '{typeName}' size ({size}B) exceeds frame capacity of {MaxPayloadSize}B."
        );
    }

    #endregion
}
