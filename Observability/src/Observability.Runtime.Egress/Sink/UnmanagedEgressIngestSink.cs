using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Observability.Runtime.Egress.Sink;

/// <summary>
/// C-ABI function pointer sink representing the wire ingress callback.
/// Passes incoming batches directly into the Egress SPSC queue.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 8, Size = 16)]
[method: MethodImpl(MethodImplOptions.AggressiveInlining)]
public readonly unsafe struct UnmanagedEgressIngestSink(
    void* context,
    delegate* <void*, byte*, int, ulong, int> tryEnqueue
)
{
    public readonly void* Context = context;
    public readonly delegate* <void*, byte*, int, ulong, int> TryEnqueue = tryEnqueue;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Enqueue(byte* wireBuffer, int length, ulong routeMask = ulong.MaxValue)
    {
        if (TryEnqueue == null)
            return false;

        return TryEnqueue(Context, wireBuffer, length, routeMask) != 0;
    }
}
