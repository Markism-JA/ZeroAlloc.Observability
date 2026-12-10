using System.Runtime.InteropServices;

namespace Observability.Core.Control;

[StructLayout(LayoutKind.Explicit, Size = 16)]
public unsafe struct DiagnosticAckWireFrame
{
    [FieldOffset(0)]
    public uint CorrelationId;

    /// <summary>
    /// Value is defined at <see cref="DiagnosticStatusCode"/>
    /// </summary>
    [FieldOffset(4)]
    public sbyte StatusCode;

    /// <summary>
    /// Value is defined at <see cref="DiagnosticGateWireOpcode"/>
    /// </summary>
    [FieldOffset(5)]
    public byte OpCode;

    [FieldOffset(6)]
    public byte ActiveLevel;

    [FieldOffset(7)]
    public byte HasOverrides;

    [FieldOffset(8)]
    public ushort RespondingNodeId;

    [FieldOffset(10)]
    private fixed byte _reserved[6];
}
