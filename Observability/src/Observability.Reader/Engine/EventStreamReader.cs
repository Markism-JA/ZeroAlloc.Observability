using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Memory.Collections.CircularWindow;
using Observability.Core.Events;
using Observability.Reader.Filtering;

namespace Observability.Reader.Engine;

/// <summary>
/// Unmanaged, zero-allocation circular window reader for the EVNT partition.
/// Provides forward stream tailing (tail -f) and reverse chronological historical queries (grep).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct EventStreamReader
{
    public ushort NodeId;
    public int Capacity;
    public int Mask;
    public long* WriteCursorPtr;
    public CircularWindowSlot<EventEnvelope>* Slots;
    public long ReadCursor;

    public EventStreamReader(
        ushort nodeId,
        long* writeCursorPtr,
        CircularWindowSlot<EventEnvelope>* slots,
        int capacity
    )
    {
        if (writeCursorPtr == null)
            throw new ArgumentNullException(nameof(writeCursorPtr));
        if (slots == null)
            throw new ArgumentNullException(nameof(slots));
        if (capacity <= 0 || (capacity & (capacity - 1)) != 0)
            throw new ArgumentException(
                "Capacity must be a positive power of two.",
                nameof(capacity)
            );

        NodeId = nodeId;
        WriteCursorPtr = writeCursorPtr;
        Slots = slots;
        Capacity = capacity;
        Mask = capacity - 1;

        // Default: Start tailing from the current head
        ReadCursor = Volatile.Read(ref *WriteCursorPtr);
    }

    /// <summary>
    /// Snaps the read cursor to the current writing head, dropping older unread events.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SeekToHead()
    {
        ReadCursor = Volatile.Read(ref *WriteCursorPtr);
    }

    /// <summary>
    /// Snaps the read cursor to the oldest available un-overwritten entry in the circular window.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SeekToOldest()
    {
        long writeCursor = Volatile.Read(ref *WriteCursorPtr);
        ReadCursor = Math.Max(0, writeCursor - Capacity);
    }

    /// <summary>
    /// Sets the read cursor to a specific absolute monotonic sequence position.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SeekToCursor(long cursor)
    {
        ReadCursor = Math.Max(0, cursor);
    }

    /// <summary>
    /// Drains newly committed events forward (tail -f pattern) into a destination span.
    /// Automatically detects writer laps, recovers cleanly, and reports dropped frame counts.
    /// </summary>
    /// <param name="destination">Buffer to receive drained event envelopes.</param>
    /// <param name="droppedCount">Number of unread envelopes skipped due to ring buffer overrun.</param>
    /// <returns>Number of envelopes written to <paramref name="destination"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ReadLiveBatch(Span<EventEnvelope> destination, out long droppedCount)
    {
        droppedCount = 0;
        if (destination.IsEmpty || WriteCursorPtr == null || Slots == null)
            return 0;

        long writeCursor = Volatile.Read(ref *WriteCursorPtr);
        long available = writeCursor - ReadCursor;

        if (available <= 0)
            return 0; // Up to date; no new events

        // Overrun / Lap Detection: Writer has outpaced the reader past ring capacity
        if (available > Capacity)
        {
            droppedCount = available - Capacity;
            ReadCursor = writeCursor - Capacity; // Snap forward to clean boundary
        }

        int written = 0;
        while (ReadCursor < writeCursor && written < destination.Length)
        {
            int slotIdx = (int)(ReadCursor & Mask);
            ref readonly var slot = ref Slots[slotIdx];

            // Verify the writer has fully committed this slot
            if (slot.Sequence != ReadCursor)
            {
                // Slot is currently being written, or the sequence hasn't updated; stop here
                break;
            }

            // Copy a 32-byte struct by value into the output buffer
            destination[written++] = slot.Value;
            ReadCursor++;
        }

        return written;
    }

    /// <summary>
    /// Performs a reverse-chronological historical scan (grep pattern) starting from the most recent event.
    /// Short-circuits immediately when an event timestamp falls below <paramref name="minTimestampNs"/>.
    /// </summary>
    /// <param name="destination">Buffer to receive matched envelopes.</param>
    /// <param name="minTimestampNs">Inclusive lower timestamp cutoff in nanoseconds (0 = no lower bound).</param>
    /// <param name="maxTimestampNs">Inclusive upper timestamp cutoff in nanoseconds (0 = no upper bound).</param>
    /// <returns>Number of envelopes populated in <paramref name="destination"/>.</returns>
    public int QueryHistorical(
        Span<EventEnvelope> destination,
        long minTimestampNs = 0,
        long maxTimestampNs = 0
    )
    {
        if (destination.IsEmpty || WriteCursorPtr == null || Slots == null)
            return 0;

        long writeCursor = Volatile.Read(ref *WriteCursorPtr);
        long startCursor = writeCursor - 1;
        long oldestCursor = Math.Max(0, writeCursor - Capacity);

        int written = 0;

        for (long curr = startCursor; curr >= oldestCursor && written < destination.Length; curr--)
        {
            int slotIdx = (int)(curr & Mask);
            ref readonly var slot = ref Slots[slotIdx];

            // Verify slot sequence matches the target walk index
            if (slot.Sequence != curr)
                continue;

            ref readonly var env = ref slot.Value;

            // Short-circuit optimization: Events are monotonically ordered by time.
            // If the current event is older than MinTimestampNs, all prior events are guaranteed older.
            if (minTimestampNs != 0 && env.TimestampNs < minTimestampNs)
                break;

            if (maxTimestampNs != 0 && env.TimestampNs > maxTimestampNs)
                continue;

            destination[written++] = env;
        }

        return written;
    }

    /// <summary>
    /// Drains new events forward into a destination buffer, applying Tier 1 bitmasks
    /// and Tier 2 semantic grep in-place during the ring sweep.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ReadLiveBatch(
        Span<EventEnvelope> destination,
        in EventFilterDescriptor tier1,
        in EventSemanticGrepDescriptor tier2,
        delegate* <uint, ulong, ulong, char*, int, int> formatter,
        out long droppedCount
    )
    {
        droppedCount = 0;
        if (destination.IsEmpty || WriteCursorPtr == null || Slots == null)
            return 0;

        long writeCursor = Volatile.Read(ref *WriteCursorPtr);
        long available = writeCursor - ReadCursor;

        if (available <= 0)
            return 0;

        // Lap / Overrun detection: Snap cursor to clean window boundary
        if (available > Capacity)
        {
            droppedCount = available - Capacity;
            ReadCursor = writeCursor - Capacity;
        }

        int written = 0;
        while (ReadCursor < writeCursor && written < destination.Length)
        {
            int slotIdx = (int)(ReadCursor & Mask);
            ref readonly var slot = ref Slots[slotIdx];

            // Verify the writer commit sequence
            if (slot.Sequence != ReadCursor)
                break;

            ref readonly var env = ref slot.Value;

            // Pipeline: Tier 1 (Hardware) -> Tier 2 (Semantic Grep)
            if (tier1.Matches(in env, NodeId))
            {
                if (!tier2.IsActive || tier2.Matches(in env, formatter))
                {
                    destination[written++] = env;
                }
            }

            ReadCursor++;
        }

        return written;
    }

    /// <summary>
    /// Backward historical traversal with immediate short-circuiting on timestamps.
    /// </summary>
    public int QueryHistorical(
        Span<EventEnvelope> destination,
        in EventFilterDescriptor tier1,
        in EventSemanticGrepDescriptor tier2,
        delegate* <uint, ulong, ulong, char*, int, int> formatter
    )
    {
        if (destination.IsEmpty || WriteCursorPtr == null || Slots == null)
            return 0;

        long writeCursor = Volatile.Read(ref *WriteCursorPtr);
        long startCursor = writeCursor - 1;
        long oldestCursor = Math.Max(0, writeCursor - Capacity);

        int written = 0;

        for (long curr = startCursor; curr >= oldestCursor && written < destination.Length; curr--)
        {
            int slotIdx = (int)(curr & Mask);
            ref readonly var slot = ref Slots[slotIdx];

            if (slot.Sequence != curr)
                continue;

            ref readonly var env = ref slot.Value;

            // Short-circuit: Ring is ordered monotonically.
            // If the current event is older than MinTimestampNs, all prior events are older as well.
            if (tier1.MinTimestampNs != 0 && env.TimestampNs < tier1.MinTimestampNs)
                break;

            if (tier1.Matches(in env, NodeId))
            {
                if (!tier2.IsActive || tier2.Matches(in env, formatter))
                {
                    destination[written++] = env;
                }
            }
        }

        return written;
    }
}
