using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core.Metrics;

namespace Observability.Reader.Filtering;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
public unsafe struct MetricFilterDescriptor
{
    public ushort TargetNodeId;
    public uint TargetMetricTypeId;
    public uint MinMetricTypeId;
    public uint MaxMetricTypeId;
    public byte TargetHighwayId;
    public long MinTimestampNs;
    public long MaxTimestampNs;
    public bool InvertMatch;

    public delegate* unmanaged<MetricSnapshotFrame*, void*, bool> CustomPredicate;
    public void* CustomPredicateContext;

    public static MetricFilterDescriptor CreateDefault() =>
        new()
        {
            TargetMetricTypeId = 0xFFFFFFFFU,
            MinMetricTypeId = 0,
            MaxMetricTypeId = uint.MaxValue,
            TargetNodeId = 0xFFFF,
            TargetHighwayId = 0xFF,
            MinTimestampNs = 0,
            MaxTimestampNs = 0,
            InvertMatch = false,
            CustomPredicate = null,
            CustomPredicateContext = null,
        };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool Matches(in MetricSnapshotFrame frame, ushort nodeId, uint metricTypeId)
    {
        bool result = MatchesCore(in frame, nodeId, metricTypeId);
        return InvertMatch ? !result : result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly bool MatchesCore(
        in MetricSnapshotFrame frame,
        ushort nodeId,
        uint metricTypeId
    )
    {
        if (TargetNodeId != 0xFFFF && TargetNodeId != nodeId)
            return false;

        if (TargetMetricTypeId != 0xFFFFFFFFU && TargetMetricTypeId != metricTypeId)
            return false;

        if (metricTypeId < MinMetricTypeId || metricTypeId > MaxMetricTypeId)
            return false;

        if (TargetHighwayId != 0xFF && frame.HighwayId != TargetHighwayId)
            return false;

        if (MinTimestampNs != 0 && frame.TimestampNs < MinTimestampNs)
            return false;

        if (MaxTimestampNs != 0 && frame.TimestampNs > MaxTimestampNs)
            return false;

        if (CustomPredicate != null)
        {
            fixed (MetricSnapshotFrame* pFrame = &frame)
            {
                if (!CustomPredicate(pFrame, CustomPredicateContext))
                    return false;
            }
        }

        return true;
    }
}
