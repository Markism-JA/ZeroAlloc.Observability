using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Observability.Runtime.Probe.Sinks;

/// <summary>
/// Function-pointer based unmanaged C-ABI sink for bulk observability streaming.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
[method: MethodImpl(MethodImplOptions.AggressiveInlining)]
public readonly unsafe struct UnmanagedObservabilityBatchSink(
    delegate* <byte*, int, void*, void> emitBatchCallback,
    void* context = null
)
{
    public readonly delegate* <byte*, int, void*, void> EmitBatchCallback = emitBatchCallback;
    public readonly void* Context = context;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Emit(byte* batchPtr, int totalWireBytes)
    {
        if (EmitBatchCallback != null)
        {
            EmitBatchCallback(batchPtr, totalWireBytes, Context);
        }
    }
}
