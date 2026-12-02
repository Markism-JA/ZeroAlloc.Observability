using System.Runtime.InteropServices;
using System.Text;

namespace Observability.Client.Metrics;

/// <summary>
/// Pure unmanaged descriptor stored directly in NativeFlatMap.
/// Size: 48 bytes (fits cleanly within a 64-byte cache line).
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 48)]
public unsafe struct MetricFormatterDescriptor
{
    public const int MaxNameLength = 39; // 39 bytes + 1 null terminator = 40 bytes

    [FieldOffset(0)]
    public delegate* <MetricSnapshotSlot*, byte*, int, int> Formatter;

    [FieldOffset(8)]
    public fixed byte NameUtf8[40];

    public MetricFormatterDescriptor(
        string name,
        delegate* <MetricSnapshotSlot*, byte*, int, int> formatter
    )
    {
        Formatter = formatter;

        fixed (byte* pName = NameUtf8)
        {
            int written = Encoding.UTF8.GetBytes(
                name.AsSpan(0, Math.Min(name.Length, MaxNameLength)),
                new Span<byte>(pName, MaxNameLength)
            );
            pName[written] = 0; // Null terminator
        }
    }

    public MetricFormatterDescriptor(
        ReadOnlySpan<byte> nameUtf8,
        delegate* <MetricSnapshotSlot*, byte*, int, int> formatter
    )
    {
        Formatter = formatter;

        fixed (byte* pName = NameUtf8)
        {
            int len = Math.Min(nameUtf8.Length, MaxNameLength);
            nameUtf8.Slice(0, len).CopyTo(new Span<byte>(pName, len));
            pName[len] = 0;
        }
    }

    public readonly ReadOnlySpan<byte> GetNameSpan()
    {
        fixed (byte* pName = NameUtf8)
        {
            int len = 0;
            while (len < MaxNameLength && pName[len] != 0)
                len++;
            return new ReadOnlySpan<byte>(pName, len);
        }
    }
}
