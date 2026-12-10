using System.Runtime.InteropServices;
using Observability.Core.Egress;

namespace Observability.Reader.Client;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
public readonly record struct DriverMetricRecord(
    ushort NodeId,
    ushort DriverId,
    ushort DriverTypeId,
    EgressDriverMetrics Snapshot
);
