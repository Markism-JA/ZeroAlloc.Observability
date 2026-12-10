using System.Runtime.CompilerServices;
using Observability.Core.Egress;
using Observability.Reader.Filtering;

namespace Observability.Reader.Client;

public sealed unsafe partial class ClusterReaderSession
{
    /// <summary>
    /// Samples the DAEM partition for a specific node using optimistic seqlock reads.
    /// Performs a read-only snapshot and does not write to the producer's shared cache lines.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TrySampleDaemonMetrics(ushort nodeId, out EgressDaemonMetrics metrics)
    {
        Unsafe.SkipInit(out metrics);

        if (_tracker.TryGetSlotIndex(nodeId, out int index))
        {
            ref readonly var slot = ref _tracker.GetSlotRef(index);
            if (slot.IsOccupied && slot.DaemonMetrics != null)
            {
                return slot.TrySampleDaemonMetrics(out metrics);
            }
        }

        return false;
    }

    /// <summary>
    /// Drains newly emitted daemon diagnostic events (DEVT) and persists the read cursor back to the node slot.
    /// </summary>
    public int ReadDaemonEvents(
        ushort nodeId,
        Span<DaemonDiagnosticEvent> destination,
        in DaemonEventFilterDescriptor filter,
        out long droppedCount
    )
    {
        droppedCount = 0;
        if (_tracker.TryGetSlotIndex(nodeId, out int index))
        {
            ref var slot = ref _tracker.GetSlotRef(index);
            if (
                slot.IsOccupied
                && slot.DaemonEventSlots != null
                && slot.DaemonEventWriteCursorPtr != null
            )
            {
                var reader = slot.CreateDaemonEventReader();
                int read = reader.ReadLiveBatch(destination, in filter, out droppedCount);
                slot.SyncDaemonCursor(in reader);
                return read;
            }
        }

        return 0;
    }
}
