using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core.Control;

namespace Observability.Runtime.Control.Driver;

[StructLayout(LayoutKind.Sequential)]
[method: MethodImpl(MethodImplOptions.AggressiveInlining)]
public readonly unsafe struct ControlDriverSlot(void* context, ControlDriverVTable vtable)
{
    public readonly void* Context = context;
    public readonly ControlDriverVTable VTable = vtable;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public sbyte SubmitCommand(ushort returnRouteToken, in DiagnosticGateCommandWireFrame command)
    {
        if (VTable.InstructControlChange == null)
            return DiagnosticStatusCode.PreconditionFailed;

        fixed (DiagnosticGateCommandWireFrame* pCmd = &command)
        {
            return VTable.InstructControlChange(Context, returnRouteToken, pCmd);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void EmitAck(ushort returnRouteToken, in DiagnosticAckWireFrame ack)
    {
        if (VTable.ReceiveControlResponse == null)
            return;

        fixed (DiagnosticAckWireFrame* pAck = &ack)
        {
            VTable.ReceiveControlResponse(Context, returnRouteToken, pAck);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Start()
    {
        if (VTable.Start != null)
            return VTable.Start(Context);
        return 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Stop()
    {
        if (VTable.Stop != null)
            VTable.Stop(Context);
    }
}
