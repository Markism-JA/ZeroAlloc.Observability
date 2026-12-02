using System.Runtime.InteropServices;
using Observability.Core.Attributes;

namespace Observability.Probe.Primitives;

[TelemetryMetric("table_metrics_probe_daemon")]
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public partial struct ProbeDaemonMetric
{
    public ulong TotalSweeps;
    public ulong TotalEnvelopesDrained;
    public ulong TotalMetricsDrained;
    public uint LastSweepDurationNs;
    public uint MaxSweepDurationNs;
    public ushort ActiveMetricSlots;
    public ushort RegistryHighWaterMark;
    public ushort HighwayRingCount;
    public ushort Reserved;
}
