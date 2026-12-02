using System.Runtime.InteropServices;

namespace Observability.Core.Events;

[StructLayout(LayoutKind.Explicit, Size = 32)]
public struct EventEnvelope(
    long timestampNs,
    uint templateId,
    ushort nodeId,
    byte highwayId,
    byte level,
    ulong arg0,
    ulong arg1
)
{
    /// <summary>
    /// Monotonic or UTC timestamp in nanoseconds captured at the point of emission.
    /// </summary>
    [FieldOffset(0)]
    public long TimestampNs = timestampNs;

    /// <summary>
    /// Compile-time numerical template identifier mapped to the static string format catalog.
    /// </summary>
    [FieldOffset(8)]
    public uint TemplateId = templateId;

    /// <summary>
    /// Origin cluster node ID. Identifies the physical or logical host instance
    /// executing the code that produced this event.
    /// </summary>
    [FieldOffset(12)]
    public ushort NodeId = nodeId;

    /// <summary>
    /// Origin execution lane ID (0–254). Identifies the pinned worker thread or transport
    /// highway that fired the probe. Use 0xFF (255) for out-of-band or non-highway threads.
    /// </summary>
    [FieldOffset(14)]
    public byte HighwayId = highwayId;

    /// <summary>
    /// Diagnostic severity: 0=Off, 1=Critical, 2=Error, 3=Warning, 4=Info, 5=Debug, 6=Trace.
    /// </summary>
    [FieldOffset(15)]
    public byte Level = level;

    /// <summary>
    /// First 64-bit unmanaged payload register (e.g., ConnectionId, DurationNs, PeerNodeId).
    /// </summary>
    [FieldOffset(16)]
    public ulong Arg0 = arg0;

    /// <summary>
    /// Second 64-bit unmanaged payload register (e.g., SaturationRatio, DroppedCount, StatusCode).
    /// </summary>
    [FieldOffset(24)]
    public ulong Arg1 = arg1;
}
