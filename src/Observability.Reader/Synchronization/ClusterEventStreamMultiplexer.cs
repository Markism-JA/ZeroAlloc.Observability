using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core.Events;
using Observability.Reader.Discovery;
using Observability.Reader.Filtering;

namespace Observability.Reader.Synchronization;

/// <summary>
/// K-Way chronological stream merger.
/// Merges independent EVNT ring buffers across all active cluster nodes into a single
/// nanosecond-ordered stream using a bounded, cache-friendly binary min-heap with zero GC allocations.
/// </summary>
public sealed unsafe class ClusterEventStreamMultiplexer
{
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct HeapEntry
    {
        public long TimestampNs;
        public int SlotIndex;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NodeHead
    {
        public EventEnvelope Envelope;
        public bool HasItem;
    }

    private readonly ClusterTopologyTracker _tracker;
    private readonly NodeHead[] _heads;
    private readonly HeapEntry[] _heap;
    private int _heapCount;

    public ClusterEventStreamMultiplexer(ClusterTopologyTracker tracker)
    {
        _tracker = tracker ?? throw new ArgumentNullException(nameof(tracker));
        int maxNodes = tracker.MaxNodes;
        _heads = new NodeHead[maxNodes];
        _heap = new HeapEntry[maxNodes];
        _heapCount = 0;
    }

    /// <summary>
    /// Reads a batch of globally ordered chronological events across all connected nodes.
    /// Evaluates Tier 1 and Tier 2 filters at the node boundary before events enter the merge heap.
    /// </summary>
    /// <param name="destination">Buffer to receive merged, sorted event envelopes.</param>
    /// <param name="tier1">Tier 1 hardware filter descriptor.</param>
    /// <param name="tier2">Tier 2 semantic pattern grep descriptor.</param>
    /// <param name="formatter">Optional unmanaged function pointer for argument decoding.</param>
    /// <param name="totalDroppedFrames">Accumulated dropped frames detected across all nodes due to buffer overruns.</param>
    /// <returns>Number of envelopes written to <paramref name="destination"/>.</returns>
    public int ReadMergedLiveBatch(
        Span<EventEnvelope> destination,
        in EventFilterDescriptor tier1,
        in EventSemanticGrepDescriptor tier2,
        delegate* <uint, ulong, ulong, char*, int, int> formatter,
        out long totalDroppedFrames
    )
    {
        totalDroppedFrames = 0;
        if (destination.IsEmpty)
            return 0;

        int written = 0;
        Span<EventEnvelope> singleFetch = stackalloc EventEnvelope[1];

        // Synchronize heap with active nodes in the topology tracker
        PrimeHeadsAndRebuildHeap(in tier1, in tier2, formatter, ref totalDroppedFrames);

        // Pop min timestamp, write to destination, replenish node, sift down
        while (written < destination.Length && _heapCount > 0)
        {
            int topSlotIdx = _heap[0].SlotIndex;
            ref var topHead = ref _heads[topSlotIdx];

            // Emit globally the earliest event
            destination[written++] = topHead.Envelope;
            topHead.HasItem = false;

            // Direct by-ref slot access using the internal array index
            ref var slot = ref _tracker.GetSlotRef(topSlotIdx);
            if (slot.IsOccupied && slot.EventSlots != null && slot.EventWriteCursorPtr != null)
            {
                var reader = slot.CreateEventReader();
                int drained = reader.ReadLiveBatch(
                    singleFetch,
                    in tier1,
                    in tier2,
                    formatter,
                    out long dropped
                );
                totalDroppedFrames += dropped;

                if (drained > 0)
                {
                    topHead.Envelope = singleFetch[0];
                    topHead.HasItem = true;
                    slot.SyncCursor(in reader); // Mutates tracker slot cursor by-ref

                    _heap[0] = new HeapEntry
                    {
                        TimestampNs = topHead.Envelope.TimestampNs,
                        SlotIndex = topSlotIdx,
                    };
                    SiftDown(0);
                    continue;
                }

                slot.SyncCursor(in reader);
            }

            // Node stream depleted or unmapped; remove root from heap: O(log K)
            RemoveRoot();
        }

        return written;
    }

    private void PrimeHeadsAndRebuildHeap(
        in EventFilterDescriptor tier1,
        in EventSemanticGrepDescriptor tier2,
        delegate* <uint, ulong, ulong, char*, int, int> formatter,
        ref long totalDroppedFrames
    )
    {
        Span<EventEnvelope> singleFetch = stackalloc EventEnvelope[1];
        _heapCount = 0;

        for (int i = 0; i < _heads.Length; i++)
        {
            ref var slot = ref _tracker.GetSlotRef(i);
            if (!slot.IsOccupied || slot.EventSlots == null || slot.EventWriteCursorPtr == null)
            {
                _heads[i].HasItem = false;
                continue;
            }

            ref var head = ref _heads[i];

            // If the head is empty, fetch the next candidate
            if (!head.HasItem)
            {
                var reader = slot.CreateEventReader();
                int drained = reader.ReadLiveBatch(
                    singleFetch,
                    in tier1,
                    in tier2,
                    formatter,
                    out long dropped
                );
                totalDroppedFrames += dropped;

                if (drained > 0)
                {
                    head.Envelope = singleFetch[0];
                    head.HasItem = true;
                }

                slot.SyncCursor(in reader); // Persists cursor into the tracker's slot
            }

            // Register into min-heap if a valid event is ready
            if (head.HasItem)
            {
                _heap[_heapCount++] = new HeapEntry
                {
                    TimestampNs = head.Envelope.TimestampNs,
                    SlotIndex = i,
                };
            }
        }

        // Heapify min-heap in O(K) time
        for (int i = (_heapCount >> 1) - 1; i >= 0; i--)
        {
            SiftDown(i);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void SiftDown(int index)
    {
        HeapEntry current = _heap[index];
        int count = _heapCount;
        int half = count >> 1;

        // Min-Heap: Parent is less than or equal to children
        while (index < half)
        {
            int child = (index << 1) + 1;
            int right = child + 1;

            if (right < count && _heap[right].TimestampNs < _heap[child].TimestampNs)
            {
                child = right;
            }

            if (current.TimestampNs <= _heap[child].TimestampNs)
                break;

            _heap[index] = _heap[child];
            index = child;
        }

        _heap[index] = current;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void RemoveRoot()
    {
        int lastIdx = --_heapCount;
        if (lastIdx > 0)
        {
            _heap[0] = _heap[lastIdx];
            SiftDown(0);
        }
    }
}
