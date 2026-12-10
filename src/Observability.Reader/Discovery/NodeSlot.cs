using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Memory.Collections.CircularWindow;
using Observability.Core.Egress;
using Observability.Core.Events;
using Observability.Core.Metrics;
using Observability.Reader.Engine;
using Observability.Reader.Filtering;
using Platform.Memory;
using Platform.Memory.Shared;

namespace Observability.Reader.Discovery;

[StructLayout(LayoutKind.Sequential)]
public unsafe struct NodeSlot
{
    public bool IsOccupied;
    public ushort NodeId;
    public long CreatedTimestampTicks;
    public NodeLivenessState Liveness;
    public NodePartitionMap Partitions;
    public NativeMemoryMap? MemoryMap;
    public SharedMemorySuperblock* Superblock;

    // Pre-resolved pointers (DAEM)
    public EgressDaemonMetrics* DaemonMetrics;

    // Pre-resolved pointers (DEVT)
    public long* DaemonEventWriteCursorPtr;
    public DaemonDiagnosticEvent* DaemonEventSlots;
    public int DaemonEventCapacity;
    public int DaemonEventMask;
    public long DaemonEventReadCursor;

    // Pre-resolved pointers (DRVM)
    public EgressDriverMetrics* DriverMetrics;
    public int DriverSlotCount;

    // Pre-resolved pointers (METR)
    public MetricRegistry* MetricRegistry;
    public DoubleBufferedSlot* MetricSlots;
    public int MetricSlotCount;

    // Pre-resolved pointers (EVNT)
    public long* EventWriteCursorPtr;
    public CircularWindowSlot<EventEnvelope>* EventSlots;
    public int EventCapacity;
    public int EventMask;
    public long EventReadCursor;

    public long LastObservedSweepTicks;

    #region Driver Helpers

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool TrySampleDriverMetrics(ushort driverId, out EgressDriverMetrics metrics)
    {
        return DriverMetricsReader.TryReadSlot(
            DriverMetrics,
            DriverSlotCount,
            driverId,
            out metrics
        );
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly int SweepDriverMetrics(
        Span<Client.DriverMetricRecord> destination,
        in DriverMetricFilterDescriptor filter,
        ref ushort cursorDriverId
    )
    {
        return DriverMetricsReader.SweepBatch(
            DriverMetrics,
            DriverSlotCount,
            NodeId,
            destination,
            in filter,
            ref cursorDriverId
        );
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly int GetActiveDriverIds(Span<ushort> destination)
    {
        return DriverMetricsReader.GetActiveDriverIds(DriverMetrics, DriverSlotCount, destination);
    }

    #endregion


    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly EventStreamReader CreateEventReader() =>
        new()
        {
            NodeId = NodeId,
            Capacity = EventCapacity,
            Mask = EventMask,
            WriteCursorPtr = EventWriteCursorPtr,
            Slots = EventSlots,
            ReadCursor = EventReadCursor,
        };

    /// <summary>
    /// Creates an active DaemonEventStreamReader struct binding to this node's DEVT partition.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly DaemonEventStreamReader CreateDaemonEventReader() =>
        new()
        {
            NodeId = NodeId,
            Capacity = DaemonEventCapacity,
            Mask = DaemonEventMask,
            WriteCursorPtr = DaemonEventWriteCursorPtr,
            Slots = DaemonEventSlots,
            ReadCursor = DaemonEventReadCursor,
        };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SyncCursor(in EventStreamReader reader) => EventReadCursor = reader.ReadCursor;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SyncDaemonCursor(in DaemonEventStreamReader reader) =>
        DaemonEventReadCursor = reader.ReadCursor;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool TrySampleDaemonMetrics(out EgressDaemonMetrics metrics) =>
        SeqlockReader.TryRead(DaemonMetrics, out metrics) == SeqlockReadStatus.Success;

    /// <summary>
    /// Performs an O(1) point lookup by MetricTypeId directly against the mapped shared registry table.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool TryReadMetric(uint metricTypeId, out MetricSnapshotFrame frame) =>
        DoubleBufferReader.TryReadMetric(MetricSlots, MetricRegistry, metricTypeId, out frame);

    /// <summary>
    /// Sweeps active metrics across the slab. Traverses up to the registered metric count to avoid scanning dead slots.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly int SweepMetrics(Span<MetricRecord> destination, ref ushort cursorTypeId)
    {
        int effectiveLimit =
            MetricRegistry != null
                ? Math.Min(MetricRegistry->AllocatedCount, MetricSlotCount)
                : MetricSlotCount;

        return DoubleBufferReader.SweepBatch(
            MetricSlots,
            effectiveLimit,
            NodeId,
            destination,
            ref cursorTypeId
        );
    }

    /// <summary>
    /// Sweeps have only mutated metrics since the previous observation pass.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly int SweepMutatedMetrics(
        Span<int> lastObservedSequences,
        Span<MetricRecord> destination,
        ref ushort cursorTypeId
    )
    {
        int effectiveLimit =
            MetricRegistry != null
                ? Math.Min(MetricRegistry->AllocatedCount, MetricSlotCount)
                : MetricSlotCount;

        return DoubleBufferReader.SweepMutations(
            MetricSlots,
            effectiveLimit,
            NodeId,
            lastObservedSequences,
            destination,
            ref cursorTypeId
        );
    }
}
