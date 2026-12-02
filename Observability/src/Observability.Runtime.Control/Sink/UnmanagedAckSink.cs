using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core.Control;
using Observability.Runtime.Control.Router;

namespace Observability.Runtime.Control.Sink;

/// <summary>
/// Egress sink: The engine gate emits processed acknowledgments back out to wire drivers.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 8, Size = 16)]
[method: MethodImpl(MethodImplOptions.AggressiveInlining)]
public readonly unsafe struct UnmanagedAckSink(
    void* context,
    delegate* <void*, ushort, DiagnosticAckWireFrame*, void> emitAck
) : IDisposable
{
    public readonly void* Context = context;
    public readonly delegate* <void*, ushort, DiagnosticAckWireFrame*, void> EmitAck = emitAck;

    /// <summary>
    /// Gets an unbound, no-op sink instance that silently drops all outgoing acknowledgments.
    /// </summary>
    public static UnmanagedAckSink Null => default;

    public bool IsBound => EmitAck != null;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Ack(ushort returnRouteToken, in DiagnosticAckWireFrame ack)
    {
        if (EmitAck == null)
            return;

        fixed (DiagnosticAckWireFrame* pAck = &ack)
        {
            EmitAck(Context, returnRouteToken, pAck);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Dispose()
    {
        if (Context != null)
        {
            ControlRouter.ReleaseAckContext((ControlAckContext*)Context);
        }
    }
}
