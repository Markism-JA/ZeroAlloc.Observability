using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Observability.Runtime.Probe.Sinks;

/// <summary>
/// Function pointer-based unmanaged C-ABI sink to invoke flush for all metrics and event streaming.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
[method: MethodImpl(MethodImplOptions.AggressiveInlining)]
public readonly unsafe struct UnmanagedFlushSink(
    delegate* <void*, void> flushCallback,
    void* context = null
)
{
    public readonly delegate* <void*, void> FlushCallback = flushCallback;
    public readonly void* Context = context;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Flush()
    {
        if (FlushCallback != null)
        {
            FlushCallback(Context);
        }
    }
}
