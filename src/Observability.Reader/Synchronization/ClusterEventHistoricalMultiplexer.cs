using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core.Events;
using Observability.Reader.Discovery;
using Observability.Reader.Filtering;

namespace Observability.Reader.Synchronization;

/// <summary>
/// K-Way reverse-chronological stream merger.
/// Scans backward across all active node EVNT windows, outputting events in descending
/// order (T_new -> T_old) using a bounded binary max-heap with zero GC allocations.
/// </summary>
public sealed unsafe class ClusterEventHistoricalMultiplexer
{
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct HeapEntry
    {
        public long TimestampNs;
        public int SlotIndex;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NodeHistoryHead
    {
        public EventEnvelope Envelope;
        public long CurrentCursor;
        public long OldestCursor;
        public bool HasItem;
        public bool IsExhausted;
    }

    private readonly ClusterTopologyTracker _tracker;
    private readonly NodeHistoryHead[] _heads;
    private readonly HeapEntry[] _heap;
    private int _heapCount;

    public ClusterEventHistoricalMultiplexer(ClusterTopologyTracker tracker)
    {
        _tracker = tracker ?? throw new ArgumentNullException(nameof(tracker));
        int maxNodes = tracker.MaxNodes;
        _heads = new NodeHistoryHead[maxNodes];
        _heap = new HeapEntry[maxNodes];
        _heapCount = 0;
    }

    /// <summary>
    /// Executes a reverse-chronological snapshot scan across all connected nodes,
    /// populating destination in descending order (newest events first).
    /// </summary>
    public int QueryClusterHistory(
        Span<EventEnvelope> destination,
        in EventFilterDescriptor tier1,
        in EventSemanticGrepDescriptor tier2,
        delegate* <uint, ulong, ulong, char*, int, int> formatter
    )
    {
        if (destination.IsEmpty)
            return 0;

        // Initialize backward walk cursors and seed the max-heap
        InitializeWalkers(in tier1, in tier2, formatter);

        int written = 0;

        // Pop max timestamp, write to destination, replenish node backward, sift down
        while (written < destination.Length && _heapCount > 0)
        {
            int topSlotIdx = _heap[0].SlotIndex;
            ref var head = ref _heads[topSlotIdx];

            destination[written++] = head.Envelope;
            head.HasItem = false;

            // Direct O(1) by-ref access to the tracker's internal slot table
            ref var slot = ref _tracker.GetSlotRef(topSlotIdx);
            if (slot.IsOccupied)
            {
                if (TryFetchPreviousEvent(ref slot, ref head, in tier1, in tier2, formatter))
                {
                    // Update max-heap root and sift down
                    _heap[0] = new HeapEntry
                    {
                        TimestampNs = head.Envelope.TimestampNs,
                        SlotIndex = topSlotIdx,
                    };
                    SiftDown(0);
                    continue;
                }
            }

            // Node backward walk exhausted; remove root
            RemoveRoot();
        }

        return written;
    }

    private void InitializeWalkers(
        in EventFilterDescriptor tier1,
        in EventSemanticGrepDescriptor tier2,
        delegate* <uint, ulong, ulong, char*, int, int> formatter
    )
    {
        _heapCount = 0;

        for (int i = 0; i < _heads.Length; i++)
        {
            ref var head = ref _heads[i];
            head.HasItem = false;
            head.IsExhausted = true;

            // Direct O(1) ref access using array slot index i
            ref var slot = ref _tracker.GetSlotRef(i);
            if (!slot.IsOccupied || slot.EventSlots == null || slot.EventWriteCursorPtr == null)
                continue;

            long writeCursor = Volatile.Read(ref *slot.EventWriteCursorPtr);
            if (writeCursor <= 0)
                continue;

            head.CurrentCursor = writeCursor - 1;
            head.OldestCursor = Math.Max(0, writeCursor - slot.EventCapacity);
            head.IsExhausted = false;

            if (TryFetchPreviousEvent(ref slot, ref head, in tier1, in tier2, formatter))
            {
                _heap[_heapCount++] = new HeapEntry
                {
                    TimestampNs = head.Envelope.TimestampNs,
                    SlotIndex = i,
                };
            }
        }

        // Heapify max-heap in O(K) time
        for (int i = (_heapCount >> 1) - 1; i >= 0; i--)
        {
            SiftDown(i);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryFetchPreviousEvent(
        ref NodeSlot slot,
        ref NodeHistoryHead head,
        in EventFilterDescriptor tier1,
        in EventSemanticGrepDescriptor tier2,
        delegate* <uint, ulong, ulong, char*, int, int> formatter
    )
    {
        int mask = slot.EventMask;
        var slots = slot.EventSlots;
        ushort nodeId = slot.NodeId;

        while (!head.IsExhausted && head.CurrentCursor >= head.OldestCursor)
        {
            long curr = head.CurrentCursor--;
            int slotIdx = (int)(curr & mask);
            ref readonly var ringSlot = ref slots[slotIdx];

            // Verify writer commit sequence to skip in-flight writes
            if (ringSlot.Sequence != curr)
                continue;

            ref readonly var env = ref ringSlot.Value;

            // Short-circuit optimization: Ring is monotonic in time.
            // If the event is older than MinTimestampNs, all preceding events are guaranteed older.
            if (tier1.MinTimestampNs != 0 && env.TimestampNs < tier1.MinTimestampNs)
            {
                head.IsExhausted = true;
                return false;
            }

            // Upper bound check (skip newer events until we hit the upper bound)
            if (tier1.MaxTimestampNs != 0 && env.TimestampNs > tier1.MaxTimestampNs)
                continue;

            if (tier1.Matches(in env, nodeId))
            {
                if (!tier2.IsActive || tier2.Matches(in env, formatter))
                {
                    head.Envelope = env;
                    head.HasItem = true;
                    return true;
                }
            }
        }

        head.IsExhausted = true;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void SiftDown(int index)
    {
        HeapEntry current = _heap[index];
        int count = _heapCount;
        int half = count >> 1;

        // Max-Heap: Parent is greater than or equal to children
        while (index < half)
        {
            int child = (index << 1) + 1;
            int right = child + 1;

            if (right < count && _heap[right].TimestampNs > _heap[child].TimestampNs)
            {
                child = right;
            }

            if (current.TimestampNs >= _heap[child].TimestampNs)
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
