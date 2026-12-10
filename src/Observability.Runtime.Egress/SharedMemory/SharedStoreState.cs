using System.Runtime.InteropServices;
using Memory.Collections.CircularWindow;
using Observability.Core.Egress;
using Observability.Core.Events;

namespace Observability.Runtime.Egress.SharedMemory;

/// <summary>
/// 64-byte (single cache line) unmanaged state descriptor passed as context
/// across native driver VTable callbacks.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 64)]
public unsafe struct SharedStoreState
{
    #region 8-byte Aligned Pointer section (Offsets 0 - 47)

    [FieldOffset(0)]
    public EgressDaemonMetrics* DaemonMetrics;

    [FieldOffset(8)]
    public DoubleBufferedSlot* MetricSlots;

    [FieldOffset(16)]
    public long* EventWriteCursorPtr;

    [FieldOffset(24)]
    public CircularWindowSlot<EventEnvelope>* EventSlots;

    [FieldOffset(32)]
    public EgressDriverMetrics* DriverMetrics;

    [FieldOffset(40)]
    public MetricRegistry* MetricRegistry;

    #endregion

    #region 4-byte Aligned Integer section (Offsets 48 - 59)

    [FieldOffset(48)]
    public int MaxMetricTypes;

    [FieldOffset(52)]
    public int EventCapacity;

    [FieldOffset(56)]
    public int EventMask;

    #endregion

    #region Padding to fit to 64-byte boundary

    [FieldOffset(60)]
    private fixed byte _pad[4];

    #endregion
}
