using System.Runtime.CompilerServices;
using Observability.Core.Control;
using Observability.Runtime.Control.Driver;

namespace Observability.Runtime.Control.Router;

public static unsafe class ControlAckDispatch
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void FastEmitAck(
        void* context,
        ushort returnRouteToken,
        DiagnosticAckWireFrame* pAck
    )
    {
        var ctx = (ControlAckContext*)context;
        if (ctx == null || pAck == null || Volatile.Read(ref ctx->IsActive) == 0)
            return;

        Interlocked.Increment(ref ctx->ActiveOperations);
        try
        {
            // Re-verify under active operation registration to prevent teardown race
            if (Volatile.Read(ref ctx->IsActive) == 0)
                return;

            byte driverId = (byte)(
                (returnRouteToken >> ControlRouter.RouteTokenDriverShift)
                & ControlRouter.RouteTokenDriverMask
            );
            ushort clientToken = (ushort)(returnRouteToken & ControlRouter.RouteTokenClientMask);

            if (driverId >= ctx->MaxDrivers)
                return;

            SlotEntry* entry = ctx->Slots + driverId;
            if (Volatile.Read(ref entry->IsActive) == 1)
            {
                entry->Slot.EmitAck(clientToken, in *pAck);
            }
        }
        finally
        {
            Interlocked.Decrement(ref ctx->ActiveOperations);
        }
    }
}
