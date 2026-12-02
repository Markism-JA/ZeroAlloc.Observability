using System.Runtime.InteropServices;

namespace Observability.Client.Events;

/// <summary>
/// 288-byte unmanaged log item stored in NativeCircularWindow.
/// 32 bytes metadata + 256 bytes inline UTF-8 payload.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 288)]
public unsafe struct ClientLogWindowItem
{
    public const int MaxTextBytes = 255;

    [FieldOffset(0)]
    public long TimestampNs;

    [FieldOffset(8)]
    public uint ChannelId;

    [FieldOffset(12)]
    public ushort ClientId;

    [FieldOffset(14)]
    public byte HighwayId;

    [FieldOffset(15)]
    public byte Level;

    [FieldOffset(16)]
    public ushort TextLength;

    [FieldOffset(18)]
    public fixed byte Utf8Text[MaxTextBytes + 1]; // Null-terminated

    public ClientLogWindowItem(
        long timestampNs,
        uint channelId,
        ushort clientId,
        byte highwayId,
        DiagnosticLevel level,
        ReadOnlySpan<byte> utf8Text
    )
    {
        TimestampNs = timestampNs;
        ChannelId = channelId;
        ClientId = clientId;
        HighwayId = highwayId;
        Level = (byte)level;

        int len = Math.Min(utf8Text.Length, MaxTextBytes);
        TextLength = (ushort)len;

        fixed (byte* pDest = Utf8Text)
        {
            if (len > 0)
            {
                fixed (byte* pSrc = utf8Text)
                {
                    Buffer.MemoryCopy(pSrc, pDest, MaxTextBytes, len);
                }
            }
            pDest[len] = 0;
        }
    }

    public readonly ReadOnlySpan<byte> TextSpan
    {
        get
        {
            fixed (byte* p = Utf8Text)
            {
                return new ReadOnlySpan<byte>(p, TextLength);
            }
        }
    }
}
