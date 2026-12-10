using Observability.Core.Egress;
using Platform.Memory.Shared;

namespace Observability.Runtime.Egress.SharedMemory;

public static class SharedMemSegments
{
    public static readonly uint DaemonMetrics = FourCC.Make(Segments.DaemonMetricsSegment); // Header & Seqlock
    public static readonly uint DaemonEvents = FourCC.Make(Segments.DaemonEventSegment); // CircularWindow (Cursor + Slots)
    public static readonly uint DriverMetrics = FourCC.Make(Segments.DriverMetricsSegment);
    public static readonly uint MetricSlab = FourCC.Make(Segments.MetricSlabSegment); // 4096 * DoubleBufferedSlot (192B)
    public static readonly uint EventWindow = FourCC.Make(Segments.EventWindowSegment); // CircularWindow (Cursor + Slots)
}
