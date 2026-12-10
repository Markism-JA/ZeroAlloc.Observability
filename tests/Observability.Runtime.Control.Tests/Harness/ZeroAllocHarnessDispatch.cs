using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core.Control;

namespace Observability.Runtime.Control.Tests.Harness;

/// <summary>
/// Cache-aligned unmanaged counter block for tracking zero-allocation dispatch and ACK execution.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 8)]
public struct ZeroAllocCounters
{
    public long CommandsReceived;
    public long AcksReceived;
}

public static unsafe class ZeroAllocHarnessDispatch
{
    /// <summary>
    /// Command ingress hook: increments <see cref="ZeroAllocCounters.CommandsReceived"/> via context pointer.
    /// Matches <c>delegate* &lt;void*, ushort, DiagnosticGateCommandWireFrame*, int&gt;</c>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int TryEnqueueCommand(
        void* context,
        ushort token,
        DiagnosticGateCommandWireFrame* pCmd
    )
    {
        if (context == null || pCmd == null)
            return 0;

        Interlocked.Increment(ref ((ZeroAllocCounters*)context)->CommandsReceived);
        return 1;
    }

    /// <summary>
    /// ACK delivery callback: increments <see cref="ZeroAllocCounters.AcksReceived"/> via context pointer.
    /// Matches <see cref="ControlDriverVTable.ReceiveControlResponse"/> signature:
    /// <c>delegate* &lt;void*, ushort, DiagnosticAckWireFrame*, void&gt;</c>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void OnReceiveControlResponse(
        void* context,
        ushort clientToken,
        DiagnosticAckWireFrame* pAck
    )
    {
        if (context == null || pAck == null)
            return;

        Interlocked.Increment(ref ((ZeroAllocCounters*)context)->AcksReceived);
    }
}
