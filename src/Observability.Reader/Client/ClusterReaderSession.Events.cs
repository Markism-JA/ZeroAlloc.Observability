using System.Runtime.CompilerServices;
using Observability.Core.Events;
using Observability.Reader.Filtering;

namespace Observability.Reader.Client;

public sealed unsafe partial class ClusterReaderSession
{
    /// <summary>
    /// Reads a globally ordered batch of chronological events merged across all active cluster nodes.
    /// Applies Tier 1 hardware bitmasks and Tier 2 semantic grep in-place.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ReadMergedEvents(
        Span<EventEnvelope> destination,
        in EventFilterDescriptor tier1,
        in EventSemanticGrepDescriptor tier2,
        delegate* <uint, ulong, ulong, char*, int, int> formatter,
        out long totalDroppedFrames
    )
    {
        return _multiplexer.ReadMergedLiveBatch(
            destination,
            in tier1,
            in tier2,
            formatter,
            out totalDroppedFrames
        );
    }

    /// <summary>
    /// Executes a backward chronological historical query against a specific node's EVNT partition.
    /// </summary>
    public int QueryNodeHistory(
        ushort nodeId,
        Span<EventEnvelope> destination,
        in EventFilterDescriptor tier1,
        in EventSemanticGrepDescriptor tier2,
        delegate* <uint, ulong, ulong, char*, int, int> formatter
    )
    {
        if (_tracker.TryGetSlotIndex(nodeId, out int index))
        {
            ref readonly var slot = ref _tracker.GetSlotRef(index);
            if (slot.IsOccupied && slot.EventSlots != null && slot.EventWriteCursorPtr != null)
            {
                var reader = slot.CreateEventReader();
                return reader.QueryHistorical(destination, in tier1, in tier2, formatter);
            }
        }

        return 0;
    }

    /// <summary>
    /// Scans backward across all active cluster nodes simultaneously,
    /// returning events in descending order (T_new -> T_old).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int QueryClusterHistory(
        Span<EventEnvelope> destination,
        in EventFilterDescriptor tier1,
        in EventSemanticGrepDescriptor tier2,
        delegate* <uint, ulong, ulong, char*, int, int> formatter
    )
    {
        return _eventHistoricalMultiplexer.QueryClusterHistory(
            destination,
            in tier1,
            in tier2,
            formatter
        );
    }
}
