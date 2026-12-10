using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core.Control;

namespace Observability.Runtime.Probe.Sinks;

[StructLayout(LayoutKind.Sequential)]
[method: MethodImpl(MethodImplOptions.AggressiveInlining)]
public readonly unsafe struct UnmanagedGateResponseSink(
    delegate* <ushort, DiagnosticAckWireFrame*, void*, void> emitAckCallback,
    void* context = null
)
{
    public readonly void* Context = context;
    public readonly delegate* <ushort, DiagnosticAckWireFrame*, void*, void> EmitAckCallback =
        emitAckCallback;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void EmitAck(ushort returnRouteToken, in DiagnosticAckWireFrame ack)
    {
        fixed (DiagnosticAckWireFrame* pAck = &ack)
        {
            EmitAckCallback(returnRouteToken, pAck, Context);
        }
    }
}
