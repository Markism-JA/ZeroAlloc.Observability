using System.Runtime.InteropServices;
using Memory.Collections.Spsc;
using Observability.Runtime.Egress.Engine;
using Platform.Threading;

namespace Observability.Runtime.Egress.Hosting;

/// <summary>
/// 64-byte cache-aligned port descriptor mapping an isolated SPSC ring and daemon wake handle.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 64)]
public unsafe struct IngestPortContext
{
    // Bytes 0–7: Inbound SPSC ring pointer
    [FieldOffset(0)]
    public NativeSpscRing<EgressWireBatch>* Ring;

    // Bytes 8–23: 16-byte unmanaged parker handle (void* osHandle, int* isSleepingFlag)
    [FieldOffset(8)]
    public NativeThreadParkerHandle WakeHandle;

    // Bytes 24–27: Port active circuit breaker (1 = Active, 0 = Inactive / Disposed)
    [FieldOffset(24)]
    public int IsActive;

    // Bytes 28–31: Port index
    [FieldOffset(28)]
    public int PortIndex;

    // Bytes 32–63: Reserved cache line padding
}
