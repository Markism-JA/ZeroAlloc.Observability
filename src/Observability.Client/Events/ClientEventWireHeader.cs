using System.Runtime.InteropServices;

namespace Observability.Client.Events;

/// <summary>
/// 24-byte unmanaged wire header preceding every variable-length UTF-8 string event.
/// 8-byte aligned, identical layout across both Mirrored SPSC (In-Band) and Mirrored MPSC (OOB).
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 8, Size = 24)]
public struct ClientEventWireHeader(
    long timestampNs,
    uint channelId,
    ushort clientId,
    byte highwayId,
    DiagnosticLevel level,
    ushort payloadLength
)
{
    public long TimestampNs = timestampNs; // 8 bytes: Monotonic nanoseconds
    public uint ChannelId = channelId; // 4 bytes: Subsystem category ID (FNV-1a or static ID)
    public ushort ClientId = clientId; // 2 bytes: Client session or logical node ID
    public byte HighwayId = highwayId; // 1 byte:  Lane ID (0 = Sim, 1 = Net, 0xFF = OOB)
    public byte Level = (byte)level; // 1 byte:  DiagnosticLevel
    public ushort PayloadLength = payloadLength; // 2 bytes: Exact UTF-8 byte length
    public byte Flags = 0; // 1 byte:  Reserved for compression/encoding flags
    private byte _reserved = 0; // 1 byte:  Padding byte
    private uint _padding = 0; // 4 bytes: Explicit alignment to 24B (Pack = 8)
}
