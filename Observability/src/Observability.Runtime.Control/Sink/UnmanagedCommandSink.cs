using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core.Control;

namespace Observability.Runtime.Control.Sink;

/// <summary>
/// Ingress sink: Transport drivers enqueue incoming wire frames into the engine gate.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 8, Size = 16)]
[method: MethodImpl(MethodImplOptions.AggressiveInlining)]
public readonly unsafe struct UnmanagedCommandSink(
    void* context,
    delegate* <void*, ushort, DiagnosticGateCommandWireFrame*, int> tryEnqueue
)
{
    public readonly void* Context = context;
    public readonly delegate* <void*, ushort, DiagnosticGateCommandWireFrame*, int> TryEnqueue =
        tryEnqueue;

    /// <summary>
    /// Gets an unbound, no-op sink instance that rejects all enqueued commands.
    /// </summary>
    public static UnmanagedCommandSink Null => default;

    public bool IsBound => TryEnqueue != null;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Enqueue(ushort returnRouteToken, in DiagnosticGateCommandWireFrame command)
    {
        if (TryEnqueue == null)
            return false;

        fixed (DiagnosticGateCommandWireFrame* pCmd = &command)
        {
            return TryEnqueue(Context, returnRouteToken, pCmd) != 0;
        }
    }
}
