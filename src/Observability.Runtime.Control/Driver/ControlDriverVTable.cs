using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core.Control;

namespace Observability.Runtime.Control.Driver;

/// <summary>
/// Unmanaged function pointer dispatch table for an external control transport (e.g., UDS daemon, NATS).
/// </summary>
/// <param name="instructControlChange">
/// Inbound delivery callback. Invoked when an external transport delivers an incoming command frame.
/// Signature: <c>(void* context, ushort returnRouteToken, DiagnosticGateCommandWireFrame* pCommand) -&gt; sbyte</c>.
/// </param>
/// <param name="receiveControlResponse">
/// Outbound response callback. Invoked by the runtime to deliver an acknowledgment frame back to the client.
/// Signature: <c>(void* context, ushort returnRouteToken, DiagnosticAckWireFrame* pAck) -&gt; void</c>.
/// </param>
/// <param name="start">
/// Lifecycle startup callback. Binds transport listeners and opens connections.
/// Signature: <c>(void* context) -&gt; int</c>. Returns 0 on success.
/// </param>
/// <param name="stop">
/// Lifecycle shutdown callback. Stops transport listeners and cleans up sockets.
/// Signature: <c>(void* context) -&gt; void</c>.
/// </param>
[StructLayout(LayoutKind.Sequential)]
[method: MethodImpl(MethodImplOptions.AggressiveInlining)]
public unsafe struct ControlDriverVTable(
    delegate* <void*, ushort, DiagnosticGateCommandWireFrame*, sbyte> instructControlChange,
    delegate* <void*, ushort, DiagnosticAckWireFrame*, void> receiveControlResponse,
    delegate* <void*, int> start,
    delegate* <void*, void> stop = null
)
{
    /// <summary>
    /// Inbound: External transport delivers an incoming command frame into the runtime.
    /// </summary>
    public delegate* <void*, ushort, DiagnosticGateCommandWireFrame*, sbyte> InstructControlChange =
        instructControlChange;

    /// <summary>
    /// Outbound: Runtime emits an acknowledgment frame back to the external transport.
    /// </summary>
    public readonly delegate* <
        void*,
        ushort,
        DiagnosticAckWireFrame*,
        void> ReceiveControlResponse = receiveControlResponse;

    /// <summary>
    /// Starts the underlying transport listener (binds socket, opens connection).
    /// Returns 0 on success, non-zero error code on failure.
    /// </summary>
    public delegate* <void*, int> Start = start;

    /// <summary>
    /// Stops the underlying transport listener and tears down socket resources.
    /// </summary>
    public delegate* <void*, void> Stop = stop;

    public static ControlDriverVTable Empty => default;
}
