using System.Runtime.InteropServices;
using Observability.Core.Metrics;

namespace Observability.Reader.Engine;

/// <summary>
/// Unmanaged record containing a single sampled metric frame and its topology routing key.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 8)]
public readonly record struct MetricRecord(
    ushort NodeId,
    uint MetricTypeId,
    MetricSnapshotFrame Frame
);
