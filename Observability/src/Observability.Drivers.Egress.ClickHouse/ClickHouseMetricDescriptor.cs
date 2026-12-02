using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core.Metrics;

namespace Observability.Drivers.Egress.ClickHouse;

/// <summary>
/// Descriptor defining the serialization function pointers,
/// payload sizes, and pre-allocated HTTP paths for a specific metric type.
/// Sized to exactly 32 bytes for zero-shift hardware index scaling.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 32)]
public unsafe struct ClickHouseMetricDescriptor(
    delegate* <in MetricSnapshotFrame, uint, byte*, int, int> encoder,
    byte* httpPathUtf8,
    ushort httpPathLength,
    ushort payloadSize,
    ushort rowSize,
    ushort isConfigured
)
{
    [FieldOffset(0)]
    public readonly delegate* <in MetricSnapshotFrame, uint, byte*, int, int> Encoder = encoder;

    [FieldOffset(8)]
    public readonly byte* HttpPathUtf8 = httpPathUtf8;

    [FieldOffset(16)]
    public readonly ushort HttpPathLength = httpPathLength;

    [FieldOffset(18)]
    public readonly ushort PayloadSize = payloadSize;

    [FieldOffset(20)]
    public readonly ushort RowSize = rowSize;

    [FieldOffset(22)]
    public readonly ushort IsConfigured = isConfigured;

    [FieldOffset(24)]
    public TablePartition* Partition = null;

    /// <summary>
    /// Allocates an unmanaged null-terminated UTF-8 HTTP query buffer and instantiates the descriptor.
    /// </summary>
    public static ClickHouseMetricDescriptor Create(
        ushort payloadSize,
        delegate* <in MetricSnapshotFrame, uint, byte*, int, int> encoder,
        string httpPath
    )
    {
        byte[] utf8Bytes = System.Text.Encoding.UTF8.GetBytes(httpPath);
        byte* nativeBuffer = (byte*)NativeMemory.Alloc((nuint)utf8Bytes.Length + 1);

        fixed (byte* pSource = utf8Bytes)
        {
            Unsafe.CopyBlockUnaligned(nativeBuffer, pSource, (uint)utf8Bytes.Length);
        }
        nativeBuffer[utf8Bytes.Length] = 0;

        return new ClickHouseMetricDescriptor(
            encoder: encoder,
            httpPathUtf8: nativeBuffer,
            httpPathLength: (ushort)utf8Bytes.Length,
            payloadSize: payloadSize,
            rowSize: (ushort)(15 + payloadSize),
            isConfigured: 1
        );
    }

    public void Dispose()
    {
        if (HttpPathUtf8 != null)
        {
            NativeMemory.Free(HttpPathUtf8);
        }
    }
}
