using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Observability.Core.Egress;

[StructLayout(LayoutKind.Explicit, Size = 64)]
public unsafe struct DaemonDiagnosticEvent
{
    private const int _maxTagBytes = 32;

    [FieldOffset(0)]
    public long TimestampTicks;

    [FieldOffset(8)]
    public ulong CurrentEpoch;

    [FieldOffset(16)]
    public DaemonEventKind Kind;

    [FieldOffset(18)]
    public ushort DriverId;

    [FieldOffset(20)]
    public uint ConsecutiveFailures;

    [FieldOffset(24)]
    public int LastErrorCode;

    [FieldOffset(28)]
    public uint ContextData;

    [FieldOffset(32)]
    public fixed byte MessageTag[32];

    /// <summary>
    /// Writes a UTF-8/ASCII byte span into the fixed buffer, enforcing truncation to 31 bytes
    /// and ensuring null termination at the end.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetTag(ReadOnlySpan<byte> tagUtf8)
    {
        fixed (byte* p = MessageTag)
        {
            int len = tagUtf8.Length;
            if (len > _maxTagBytes - 1)
                len = _maxTagBytes - 1;

            if (len > 0)
            {
                Unsafe.CopyBlockUnaligned(
                    p,
                    Unsafe.AsPointer(ref MemoryMarshal.GetReference(tagUtf8)),
                    (uint)len
                );
            }
            p[len] = 0; // null termination
        }
    }

    /// <summary>
    /// Reads the raw UTF-8 byte span from the fixed buffer without heap allocations,
    /// stopping at the first null character or 32 bytes.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly ReadOnlySpan<byte> GetTagSpan()
    {
        fixed (byte* p = MessageTag)
        {
            // Scan for null terminator within the 32-byte window
            int len = 0;
            while (len < _maxTagBytes && p[len] != 0)
            {
                len++;
            }
            return new ReadOnlySpan<byte>(p, len);
        }
    }

    /// <summary>
    /// Decodes the message tag into a managed string.
    /// Returns <see cref="String.Empty"/> if no tag was set.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly string GetTagString()
    {
        ReadOnlySpan<byte> span = GetTagSpan();
        return span.IsEmpty ? string.Empty : Encoding.UTF8.GetString(span);
    }
}
