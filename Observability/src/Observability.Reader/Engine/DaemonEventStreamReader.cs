using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core.Egress;
using Observability.Reader.Filtering;

namespace Observability.Reader.Engine;

/// <summary>
/// Circular window reader for the DEVT partition.
/// Streams low-frequency daemon diagnostic events, driver failures, and circuit-breaker trips.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct DaemonEventStreamReader
{
    public ushort NodeId;
    public int Capacity;
    public int Mask;
    public long* WriteCursorPtr;
    public DaemonDiagnosticEvent* Slots;
    public long ReadCursor;

    public DaemonEventStreamReader(
        ushort nodeId,
        long* writeCursorPtr,
        DaemonDiagnosticEvent* slots,
        int capacity
    )
    {
        Debug.Assert(writeCursorPtr != null, "Write cursor pointer cannot be null.");
        Debug.Assert(slots != null, "Slots pointer cannot be null.");
        Debug.Assert(
            capacity > 0 && (capacity & (capacity - 1)) == 0,
            "Capacity must be a positive power of two."
        );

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

        ReadCursor = Volatile.Read(ref *WriteCursorPtr);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SeekToHead()
    {
        Debug.Assert(WriteCursorPtr != null, "Write cursor pointer cannot be null.");
        ReadCursor = Volatile.Read(ref *WriteCursorPtr);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SeekToOldest()
    {
        Debug.Assert(WriteCursorPtr != null, "Write cursor pointer cannot be null.");
        Debug.Assert(Capacity > 0, "Capacity must be greater than zero.");

        long writeCursor = Volatile.Read(ref *WriteCursorPtr);
        ReadCursor = Math.Max(0, writeCursor - Capacity);
    }

    /// <summary>
    /// Drains new diagnostic events forward into a destination buffer.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ReadLiveBatch(
        Span<DaemonDiagnosticEvent> destination,
        in DaemonEventFilterDescriptor filter,
        out long droppedCount
    )
    {
        droppedCount = 0;

        Debug.Assert(!destination.IsEmpty, "Destination span cannot be empty.");
        Debug.Assert(WriteCursorPtr != null, "Write cursor pointer cannot be null.");
        Debug.Assert(Slots != null, "Slots pointer cannot be null.");
        Debug.Assert(Capacity > 0, "Capacity must be greater than zero.");

        if (destination.IsEmpty || WriteCursorPtr == null || Slots == null)
            return 0;

        long writeCursor = Volatile.Read(ref *WriteCursorPtr);
        long available = writeCursor - ReadCursor;

        if (available <= 0)
            return 0;

        if (available > Capacity)
        {
            droppedCount = available - Capacity;
            ReadCursor = writeCursor - Capacity;
        }

        int written = 0;
        while (ReadCursor < writeCursor && written < destination.Length)
        {
            int slotIdx = (int)(ReadCursor & Mask);
            ref readonly var evt = ref Slots[slotIdx];

            if (filter.Matches(in evt, NodeId))
            {
                destination[written++] = evt;
            }

            ReadCursor++;
        }

        return written;
    }
}
