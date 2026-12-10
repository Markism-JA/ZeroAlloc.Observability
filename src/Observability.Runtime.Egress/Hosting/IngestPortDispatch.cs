using System.Runtime.CompilerServices;
using Observability.Runtime.Egress.Engine;

namespace Observability.Runtime.Egress.Hosting;

public static unsafe class IngestPortDispatch
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int FastTryEnqueue(void* context, byte* wireBuffer, int length, ulong routeMask)
    {
        var ctx = (IngestPortContext*)context;
        if (
            ctx == null
            || Volatile.Read(ref ctx->IsActive) == 0
            || wireBuffer == null
            || length <= 0
        )
            return 0;

        var batch = new EgressWireBatch(wireBuffer, length, routeMask);
        if (ctx->Ring->TryEnqueue(in batch))
        {
            // Zero-overhead check: only triggers OS wake if daemon thread is parked
            ctx->WakeHandle.WakeIfSleeping();
            return 1;
        }

        return 0;
    }
}
