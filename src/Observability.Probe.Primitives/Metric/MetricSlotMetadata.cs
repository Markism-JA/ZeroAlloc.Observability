namespace Observability.Probe.Primitives.Metric;

/// <summary>
/// Immutable snapshot of Cache Line 0 control-plane metadata.
/// </summary>
public readonly struct MetricSlotMetadata(
    uint metricTypeId,
    ushort nodeId,
    byte highwayId,
    byte flags,
    ushort payloadSize,
    uint sequence,
    long lastUpdatedNs
)
{
    public readonly uint MetricTypeId = metricTypeId;
    public readonly ushort NodeId = nodeId;
    public readonly byte HighwayId = highwayId;
    public readonly byte Flags = flags;
    public readonly ushort PayloadSize = payloadSize;
    public readonly uint Sequence = sequence;
    public readonly long LastUpdatedNs = lastUpdatedNs;

    public bool IsWriterActive => (Sequence & 1) != 0;
    public bool IsActive => (Flags & 1) != 0;
}
