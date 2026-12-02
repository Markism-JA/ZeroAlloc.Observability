using System.Runtime.CompilerServices;
using Observability.Core.Egress;
using Observability.Core.Metrics;
using Observability.Reader.Discovery;
using Observability.Reader.Engine;
using Observability.Reader.Filtering;

namespace Observability.Reader.Synchronization;

/// <summary>
/// Cluster-wide metrics query engine.
/// Provides composite key lookups (NodeId, MetricTypeId) and multi-node sweeps
/// using direct by-reference slot access with zero GC heap allocations.
/// </summary>
public sealed unsafe class ClusterMetricsAggregator(ClusterTopologyTracker tracker)
{
    private readonly ClusterTopologyTracker _tracker =
        tracker ?? throw new ArgumentNullException(nameof(tracker));

    /// <summary>
    /// O(1) point lookup for a specific metric on a specific node.
    /// </summary>
    /// <param name="nodeId">Logical node ID to query.</param>
    /// <param name="metricTypeId">Metric type slot ID.</param>
    /// <param name="frame">Destination struct populated on success.</param>
    /// <returns><c>true</c> if the node is connected and the metric slot has valid data.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetMetric(ushort nodeId, uint metricTypeId, out MetricSnapshotFrame frame)
    {
        Unsafe.SkipInit(out frame);

        if (_tracker.TryGetSlotIndex(nodeId, out int index))
        {
            ref readonly var slot = ref _tracker.GetSlotRef(index);
            if (slot.IsOccupied && slot.MetricSlots != null)
            {
                return slot.TryReadMetric(metricTypeId, out frame);
            }
        }

        return false;
    }

    /// <summary>
    /// Sweeps all active metrics across all connected cluster nodes into a destination buffer.
    /// Resumes across ticks using caller-managed cursors to prevent buffer truncation.
    /// </summary>
    /// <param name="destination">Buffer to receive sampled metric records.</param>
    /// <param name="filter">Hardware metric filter descriptor.</param>
    /// <param name="nodeCursor">Current slot array index (0..MaxNodes-1, updated in-place).</param>
    /// <param name="slotCursor">Current metric type ID on the active node (updated in-place).</param>
    /// <returns>Number of metric records written to <paramref name="destination"/>.</returns>
    public int SweepClusterBatch(
        Span<MetricRecord> destination,
        in MetricFilterDescriptor filter,
        ref ushort nodeCursor,
        ref ushort slotCursor
    )
    {
        if (destination.IsEmpty)
            return 0;

        int written = 0;
        int maxNodes = _tracker.MaxNodes;

        while (nodeCursor < maxNodes && written < destination.Length)
        {
            // Direct by-ref access using slot array index (not NodeId)
            ref readonly var slot = ref _tracker.GetSlotRef(nodeCursor);
            if (!slot.IsOccupied || slot.MetricSlots == null)
            {
                nodeCursor++;
                slotCursor = 0;
                continue;
            }

            int limit = Math.Min(slot.MetricSlotCount, DoubleBufferReader.MaxSupportedSlots);
            ushort currSlot = slotCursor;

            while (currSlot < limit && written < destination.Length)
            {
                DoubleBufferedSlot* rawSlot = slot.MetricSlots + currSlot;
                int activeIndex = Volatile.Read(ref rawSlot->ActiveIndex);

                if (activeIndex >= 0)
                {
                    if (
                        DoubleBufferReader.TryRead(rawSlot, out MetricSnapshotFrame frame)
                        && frame.MetricTypeId != 0
                    )
                    {
                        if (filter.Matches(in frame, slot.NodeId, frame.MetricTypeId))
                        {
                            destination[written++] = new MetricRecord(
                                slot.NodeId,
                                frame.MetricTypeId,
                                frame
                            );
                        }
                    }
                }

                currSlot++;
            }

            if (currSlot >= limit)
            {
                nodeCursor++;
                slotCursor = 0;
            }
            else
            {
                slotCursor = currSlot;
                break;
            }
        }

        if (nodeCursor >= maxNodes)
        {
            nodeCursor = 0;
            slotCursor = 0;
        }

        return written;
    }

    /// <summary>
    /// Sweeps only metrics that'd mutated across the cluster since the last pass.
    /// Requires a caller-supplied flat cache of size >= [MaxNodes * 4096].
    /// </summary>
    public int SweepClusterMutations(
        Span<MetricRecord> destination,
        Span<int> clusterLastObservedIndices,
        in MetricFilterDescriptor filter,
        ref ushort nodeCursor,
        ref ushort slotCursor
    )
    {
        if (destination.IsEmpty)
            return 0;

        int maxNodes = _tracker.MaxNodes;
        int requiredCacheLength = maxNodes * DoubleBufferReader.MaxSupportedSlots;
        if (clusterLastObservedIndices.Length < requiredCacheLength)
            return 0;

        int written = 0;

        while (nodeCursor < maxNodes && written < destination.Length)
        {
            ref readonly var slot = ref _tracker.GetSlotRef(nodeCursor);
            if (!slot.IsOccupied || slot.MetricSlots == null)
            {
                nodeCursor++;
                slotCursor = 0;
                continue;
            }

            int nodeOffset = nodeCursor * DoubleBufferReader.MaxSupportedSlots;
            int limit = Math.Min(slot.MetricSlotCount, DoubleBufferReader.MaxSupportedSlots);
            Span<int> nodeIndices = clusterLastObservedIndices.Slice(nodeOffset, limit);

            ushort currSlot = slotCursor;

            while (currSlot < limit && written < destination.Length)
            {
                DoubleBufferedSlot* rawSlot = slot.MetricSlots + currSlot;
                int activeIndex = Volatile.Read(ref rawSlot->ActiveIndex);

                if (activeIndex >= 0 && activeIndex != nodeIndices[currSlot])
                {
                    if (
                        DoubleBufferReader.TryRead(rawSlot, out MetricSnapshotFrame frame)
                        && frame.MetricTypeId != 0
                    )
                    {
                        nodeIndices[currSlot] = activeIndex;

                        if (filter.Matches(in frame, slot.NodeId, frame.MetricTypeId))
                        {
                            destination[written++] = new MetricRecord(
                                slot.NodeId,
                                frame.MetricTypeId,
                                frame
                            );
                        }
                    }
                    else if (activeIndex >= 0)
                    {
                        // Mark zeroed/unleased slots as observed to avoid re-evaluating
                        nodeIndices[currSlot] = activeIndex;
                    }
                }

                currSlot++;
            }

            if (currSlot >= limit)
            {
                nodeCursor++;
                slotCursor = 0;
            }
            else
            {
                slotCursor = currSlot;
                break;
            }
        }

        if (nodeCursor >= maxNodes)
        {
            nodeCursor = 0;
            slotCursor = 0;
        }

        return written;
    }
}
