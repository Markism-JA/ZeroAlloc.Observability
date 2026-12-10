using Observability.Core.Egress;
using Observability.Reader.Discovery;

namespace Observability.Reader.Client;

public sealed unsafe partial class ClusterReaderSession
{
    /// <summary>
    /// Gathers structural metadata, heartbeat state, and memory partition layouts for the target node.
    /// </summary>
    public bool TryInspectNode(ushort nodeId, out NodeInspectionReport report)
    {
        report = default;
        if (!_tracker.TryGetSlotIndex(nodeId, out int index))
            return false;

        ref readonly var slot = ref _tracker.GetSlotRef(index);
        if (!slot.IsOccupied || slot.Superblock == null)
            return false;

        uint activeRings = 0;
        if (slot.DaemonMetrics != null)
        {
            activeRings = Volatile.Read(ref slot.DaemonMetrics->ActiveRingCount);
        }

        var partitions = new[]
        {
            new NodePartitionReport(
                Segments.DaemonMetricsSegment,
                slot.Partitions.DaemonMetrics.Offset,
                slot.Partitions.DaemonMetrics.Length,
                slot.Partitions.DaemonMetrics.Alignment,
                (nuint)sizeof(EgressDaemonMetrics)
            ),
            new NodePartitionReport(
                Segments.DaemonEventSegment,
                slot.Partitions.DaemonEvents.Offset,
                slot.Partitions.DaemonEvents.Length,
                slot.Partitions.DaemonEvents.Alignment,
                (nuint)slot.DaemonEventCapacity
            ),
            new NodePartitionReport(
                Segments.DriverMetricsSegment,
                slot.Partitions.DriverMetrics.Offset,
                slot.Partitions.DriverMetrics.Length,
                slot.Partitions.DriverMetrics.Alignment,
                (nuint)slot.DriverSlotCount
            ),
            new NodePartitionReport(
                Segments.MetricSlabSegment,
                slot.Partitions.MetricSlab.Offset,
                slot.Partitions.MetricSlab.Length,
                slot.Partitions.MetricSlab.Alignment,
                (nuint)slot.MetricSlotCount
            ),
            new NodePartitionReport(
                Segments.EventWindowSegment,
                slot.Partitions.EventWindow.Offset,
                slot.Partitions.EventWindow.Length,
                slot.Partitions.EventWindow.Alignment,
                (nuint)slot.EventCapacity
            ),
        };

        report = new NodeInspectionReport(
            NodeId: slot.NodeId,
            Magic: slot.Superblock->Magic,
            AbiVersion: slot.Superblock->AbiVersion,
            TotalByteLength: slot.Superblock->TotalByteLength,
            CreatedTimestampTicks: slot.CreatedTimestampTicks,
            HeartbeatTicks: Volatile.Read(ref slot.Superblock->HeartbeatTicks),
            IsActive: slot.Liveness == NodeLivenessState.Active,
            ActiveRings: activeRings,
            Partitions: partitions
        );

        return true;
    }
}
