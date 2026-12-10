using System.Runtime.CompilerServices;
using Observability.Core.Egress;
using Observability.Reader.Filtering;

namespace Observability.Reader.Client;

public sealed partial class ClusterReaderSession
{
    /// <summary>
    /// Performs an O(1) point snapshot of a specific driver's metrics on a target node.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TrySampleDriverMetrics(
        ushort nodeId,
        ushort driverId,
        out EgressDriverMetrics metrics
    ) => _driverMetricsAggregator.TryGetDriverMetrics(nodeId, driverId, out metrics);

    /// <summary>
    /// Sweeps all active drivers on a single node into <paramref name="destination"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int SweepNodeDriverMetrics(
        ushort nodeId,
        Span<DriverMetricRecord> destination,
        in DriverMetricFilterDescriptor filter
    ) => _driverMetricsAggregator.SweepNodeBatch(nodeId, destination, in filter);

    /// <summary>
    /// Sweeps active drivers across all cluster nodes, preserving cursors between calls to prevent starvation.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int SweepClusterDriverMetrics(
        Span<DriverMetricRecord> destination,
        in DriverMetricFilterDescriptor filter
    )
    {
        return _driverMetricsAggregator.SweepClusterBatch(
            destination,
            in filter,
            ref _driverNodeCursor,
            ref _driverSlotCursor
        );
    }

    /// <summary>
    /// Sweeps only driver slots that have mutated since the previous sweep pass across the cluster.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int SweepMutatedClusterDriverMetrics(
        Span<DriverMetricRecord> destination,
        in DriverMetricFilterDescriptor filter
    )
    {
        return _driverMetricsAggregator.SweepClusterMutations(
            destination,
            _clusterDriverVersionCache.AsSpan(),
            in filter,
            ref _driverNodeCursor,
            ref _driverSlotCursor
        );
    }

    /// <summary>
    /// Lists all occupied driver IDs on the target node.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetActiveDriverIds(ushort nodeId, Span<ushort> destination) =>
        _driverMetricsAggregator.GetActiveDriverIds(nodeId, destination);
}
