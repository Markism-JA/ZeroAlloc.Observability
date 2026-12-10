using System.Runtime.CompilerServices;
using Observability.Core.Metrics;
using Observability.Reader.Engine;
using Observability.Reader.Filtering;

namespace Observability.Reader.Client;

public sealed unsafe partial class ClusterReaderSession
{
    /// <summary>
    /// O(1) point lookup for a specific metric slot on a target node.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetMetric(ushort nodeId, uint metricTypeId, out MetricSnapshotFrame frame) =>
        _metricsAggregator.TryGetMetric(nodeId, metricTypeId, out frame);

    /// <summary>
    /// Sweeps active metrics across all cluster nodes into <paramref name="destination"/>.
    /// Resumes across calls via internal cursors to prevent buffer truncation.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int SweepAllMetrics(Span<MetricRecord> destination, in MetricFilterDescriptor filter)
    {
        return _metricsAggregator.SweepClusterBatch(
            destination,
            in filter,
            ref _metricNodeCursor,
            ref _metricSlotCursor
        );
    }

    /// <summary>
    /// Sweeps only metric slots that have mutated since the previous sweep pass.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int SweepMutatedMetrics(Span<MetricRecord> destination, in MetricFilterDescriptor filter)
    {
        return _metricsAggregator.SweepClusterMutations(
            destination,
            _clusterMetricDeltaCache.AsSpan(),
            in filter,
            ref _metricNodeCursor,
            ref _metricSlotCursor
        );
    }

    /// <summary>
    /// Enumerates all registered metric type IDs currently active on the target node.
    /// </summary>
    public int GetActiveMetricTypeIds(ushort nodeId, Span<uint> destination)
    {
        if (_tracker.TryGetSlotIndex(nodeId, out int index))
        {
            ref readonly var slot = ref _tracker.GetSlotRef(index);
            if (slot.IsOccupied && slot.MetricSlots != null)
            {
                return DoubleBufferReader.GetActiveMetricTypeIds(
                    slot.MetricSlots,
                    slot.MetricSlotCount,
                    destination
                );
            }
        }

        return 0;
    }
}
