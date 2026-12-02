using System.Runtime.CompilerServices;
using Observability.Core.Egress;
using Observability.Reader.Client;
using Observability.Reader.Discovery;
using Observability.Reader.Engine;
using Observability.Reader.Filtering;

namespace Observability.Reader.Synchronization;

/// <summary>
/// Cluster-wide driver telemetry aggregation engine.
/// Coordinates O(1) point lookups, single-node sweeps, and multi-node cluster sweeps
/// using direct by-reference slot access with zero GC heap allocations.
/// </summary>
public sealed unsafe class ClusterDriverMetricsAggregator(ClusterTopologyTracker tracker)
{
    private readonly ClusterTopologyTracker _tracker =
        tracker ?? throw new ArgumentNullException(nameof(tracker));

    /// <summary>
    /// Performs an O(1) point lookup for a specific driver slot on a target node.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetDriverMetrics(ushort nodeId, ushort driverId, out EgressDriverMetrics metrics)
    {
        Unsafe.SkipInit(out metrics);

        if (_tracker.TryGetSlotIndex(nodeId, out int index))
        {
            ref readonly var slot = ref _tracker.GetSlotRef(index);
            if (slot.IsOccupied && slot.DriverMetrics != null)
            {
                return slot.TrySampleDriverMetrics(driverId, out metrics);
            }
        }

        return false;
    }

    /// <summary>
    /// Sweeps all active drivers on a single node into <paramref name="destination"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int SweepNodeBatch(
        ushort nodeId,
        Span<DriverMetricRecord> destination,
        in DriverMetricFilterDescriptor filter
    )
    {
        if (_tracker.TryGetSlotIndex(nodeId, out int index))
        {
            ref readonly var slot = ref _tracker.GetSlotRef(index);
            if (slot.IsOccupied && slot.DriverMetrics != null)
            {
                ushort cursor = 0;
                return slot.SweepDriverMetrics(destination, in filter, ref cursor);
            }
        }

        return 0;
    }

    /// <summary>
    /// Sweeps active drivers across all cluster nodes, preserving cursors between calls to prevent starvation.
    /// </summary>
    public int SweepClusterBatch(
        Span<DriverMetricRecord> destination,
        in DriverMetricFilterDescriptor filter,
        ref ushort nodeCursor,
        ref ushort driverCursor
    )
    {
        if (destination.IsEmpty)
            return 0;

        int written = 0;
        int maxNodes = _tracker.MaxNodes;

        while (nodeCursor < maxNodes && written < destination.Length)
        {
            ref readonly var slot = ref _tracker.GetSlotRef(nodeCursor);
            if (!slot.IsOccupied || slot.DriverMetrics == null)
            {
                nodeCursor++;
                driverCursor = 0;
                continue;
            }

            int drained = DriverMetricsReader.SweepBatch(
                slot.DriverMetrics,
                slot.DriverSlotCount,
                slot.NodeId,
                destination[written..],
                in filter,
                ref driverCursor
            );

            written += drained;

            if (driverCursor == 0)
            {
                nodeCursor++;
            }
            else
            {
                break;
            }
        }

        if (nodeCursor >= maxNodes)
        {
            nodeCursor = 0;
            driverCursor = 0;
        }

        return written;
    }

    /// <summary>
    /// Sweeps only drivers that have mutated since the last observation pass across the cluster.
    /// Requires a caller-supplied flat cache of size >= [MaxNodes * 64].
    /// </summary>
    public int SweepClusterMutations(
        Span<DriverMetricRecord> destination,
        Span<uint> clusterLastObservedVersions,
        in DriverMetricFilterDescriptor filter,
        ref ushort nodeCursor,
        ref ushort driverCursor
    )
    {
        if (destination.IsEmpty)
            return 0;

        int maxNodes = _tracker.MaxNodes;
        int requiredCacheLength = maxNodes * DriverMetricsReader.MaxDrivers;
        if (clusterLastObservedVersions.Length < requiredCacheLength)
            return 0;

        int written = 0;

        while (nodeCursor < maxNodes && written < destination.Length)
        {
            ref readonly var slot = ref _tracker.GetSlotRef(nodeCursor);
            if (!slot.IsOccupied || slot.DriverMetrics == null)
            {
                nodeCursor++;
                driverCursor = 0;
                continue;
            }

            int nodeOffset = nodeCursor * DriverMetricsReader.MaxDrivers;
            int limit = Math.Min(slot.DriverSlotCount, DriverMetricsReader.MaxDrivers);
            Span<uint> nodeVersions = clusterLastObservedVersions.Slice(nodeOffset, limit);

            ushort currDriver = driverCursor;

            while (currDriver < limit && written < destination.Length)
            {
                EgressDriverMetrics* rawSlot = slot.DriverMetrics + currDriver;
                uint currentVer = Volatile.Read(ref rawSlot->Version);

                // Even version and mutated since the previous sweep pass
                if ((currentVer & 1) == 0 && currentVer != nodeVersions[currDriver])
                {
                    if (DriverMetricsReader.TryRead(rawSlot, out EgressDriverMetrics snapshot))
                    {
                        nodeVersions[currDriver] = currentVer;

                        if (filter.Matches(in snapshot, slot.NodeId, currDriver))
                        {
                            destination[written++] = new DriverMetricRecord(
                                slot.NodeId,
                                currDriver,
                                snapshot.DriverTypeId,
                                snapshot
                            );
                        }
                    }
                    else if (snapshot.DriverTypeId == 0)
                    {
                        // Unregistered slot; mark observed to avoid hot spinning
                        nodeVersions[currDriver] = currentVer;
                    }
                }

                currDriver++;
            }

            if (currDriver >= limit)
            {
                nodeCursor++;
                driverCursor = 0;
            }
            else
            {
                driverCursor = currDriver;
                break;
            }
        }

        if (nodeCursor >= maxNodes)
        {
            nodeCursor = 0;
            driverCursor = 0;
        }

        return written;
    }

    /// <summary>
    /// Enumerates all occupied driver IDs on the target node.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetActiveDriverIds(ushort nodeId, Span<ushort> destination)
    {
        if (_tracker.TryGetSlotIndex(nodeId, out int index))
        {
            ref readonly var slot = ref _tracker.GetSlotRef(index);
            if (slot.IsOccupied && slot.DriverMetrics != null)
            {
                return slot.GetActiveDriverIds(destination);
            }
        }

        return 0;
    }
}
