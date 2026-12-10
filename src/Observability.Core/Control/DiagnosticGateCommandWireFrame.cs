using System.Runtime.InteropServices;

namespace Observability.Core.Control;

[StructLayout(LayoutKind.Explicit, Size = 16)]
public unsafe struct DiagnosticGateCommandWireFrame
{
    [FieldOffset(0)]
    public uint CorrelationId;

    [FieldOffset(4)]
    public byte Opcode;

    [FieldOffset(5)]
    public byte HighwayId;

    [FieldOffset(6)]
    public byte Level;

    [FieldOffset(7)]
    public byte Flags;

    [FieldOffset(8)]
    public ushort TargetNodeId;

    [FieldOffset(10)]
    private fixed byte _reserved[6];
}
