using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using Observability.Core.Egress;
using Observability.Core.Metrics;

namespace Observability.Reader.Engine;

/// <summary>
/// Lock-free, zero-allocation reader for the double-buffered metric slab partition (METR).
/// Guarantees torn-free reads across BufferA/BufferB without causing cache-line invalidation.
/// </summary>
public static unsafe class DoubleBufferReader
{
    public const int DefaultMaxRetries = 5;
    public const int MaxSupportedSlots = MetricSlabLayout.MaxMetricTypes;

    /// <summary>
    /// Performs an O(1) lock-free read of a specific double-buffered slot.
    /// Returns false if the slot is uninitialized (<c>ActiveIndex &lt; 0</c>),
    /// write-contested across retries, or corrupted.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryRead(
        DoubleBufferedSlot* slot,
        out MetricSnapshotFrame frame,
        int maxRetries = DefaultMaxRetries
    )
    {
        Unsafe.SkipInit(out frame);

        Debug.Assert(maxRetries > 0, "Max retries must be greater than zero.");

        if (slot == null)
            return false;

        for (int retry = 0; retry < maxRetries; retry++)
        {
            int seq1 = Volatile.Read(ref slot->Sequence);

            // Odd sequence indicates a writer is actively mutating the inactive buffer
            if ((seq1 & 1) != 0)
            {
                Thread.SpinWait(1 << Math.Min(retry, 3));
                continue;
            }

            int active1 = Volatile.Read(ref slot->ActiveIndex);
            if (active1 < 0)
                return false; // Slot has never been written

            // Acquire a barrier: ensure Sequence & ActiveIndex are loaded before touching payload memory
            Thread.MemoryBarrier();

            MetricSnapshotFrame* src = (active1 == 1) ? &slot->BufferB : &slot->BufferA;

            fixed (MetricSnapshotFrame* dst = &frame)
            {
                CopyFrame(src, dst);
            }

            // Acquire barrier: ensure payload copy completes before verifying sequence
            Thread.MemoryBarrier();

            int seq2 = Volatile.Read(ref slot->Sequence);

            // Valid snapshot requires:
            // 1. Sequence is unchanged
            // 2. Sequence is still even (no interleaved write started)
            // 3. Active buffer did not flip
            if (seq1 == seq2 && (seq2 & 1) == 0 && Volatile.Read(ref slot->ActiveIndex) == active1)
            {
                return true;
            }

            Thread.SpinWait(1 << Math.Min(retry, 3));
        }

        return false;
    }

    /// <summary>
    /// Performs an O(1) point lookup by direct slot index.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadSlot(
        DoubleBufferedSlot* slots,
        int slotIndex,
        out MetricSnapshotFrame frame
    )
    {
        Unsafe.SkipInit(out frame);

        if (slots == null || (uint)slotIndex >= MaxSupportedSlots)
            return false;

        return TryRead(slots + slotIndex, out frame);
    }

    /// <summary>
    /// Performs an O(1) point lookup by MetricTypeId via the unmanaged registry pointer.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadMetric(
        DoubleBufferedSlot* slots,
        MetricRegistry* registry,
        uint metricTypeId,
        out MetricSnapshotFrame frame
    )
    {
        Unsafe.SkipInit(out frame);

        if (slots == null || registry == null || metricTypeId == 0)
            return false;

        if (registry->TryGetSlot(metricTypeId, out int slotIndex))
        {
            if ((uint)slotIndex < MaxSupportedSlots)
            {
                return TryRead(slots + slotIndex, out frame);
            }
        }

        return false;
    }

    /// <summary>
    /// Fallback linear O(N) lookup across active slots when an unmanaged registry is unavailable.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadMetricLinear(
        DoubleBufferedSlot* slots,
        int slotCount,
        uint metricTypeId,
        out MetricSnapshotFrame frame
    )
    {
        Unsafe.SkipInit(out frame);

        if (slots == null || slotCount <= 0 || metricTypeId == 0)
            return false;

        int limit = Math.Min(slotCount, MaxSupportedSlots);

        for (int i = 0; i < limit; i++)
        {
            DoubleBufferedSlot* slot = slots + i;
            if (Volatile.Read(ref slot->ActiveIndex) >= 0)
            {
                if (TryRead(slot, out frame) && frame.MetricTypeId == metricTypeId)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Sweeps active metric slots into a caller-supplied Span buffer without allocations.
    /// Supports resumed traversal across multiple polling ticks via <paramref name="cursorSlotIndex"/>.
    /// </summary>
    public static int SweepBatch(
        DoubleBufferedSlot* slots,
        int slotCount,
        ushort nodeId,
        Span<MetricRecord> destination,
        ref ushort cursorSlotIndex
    )
    {
        if (slots == null || destination.IsEmpty || slotCount <= 0)
            return 0;

        int written = 0;
        int limit = Math.Min(slotCount, MaxSupportedSlots);
        ushort curr = cursorSlotIndex;

        while (curr < limit && written < destination.Length)
        {
            DoubleBufferedSlot* slot = slots + curr;
            if (Volatile.Read(ref slot->ActiveIndex) >= 0)
            {
                if (TryRead(slot, out MetricSnapshotFrame frame) && frame.MetricTypeId != 0)
                {
                    destination[written++] = new MetricRecord(nodeId, frame.MetricTypeId, frame);
                }
            }

            curr++;
        }

        cursorSlotIndex = (curr >= limit) ? (ushort)0 : curr;
        return written;
    }

    /// <summary>
    /// Sweeps only metric slots that have mutated since the last observation pass.
    /// Tracks versions via <paramref name="lastObservedSequences"/> in-place.
    /// </summary>
    public static int SweepMutations(
        DoubleBufferedSlot* slots,
        int slotCount,
        ushort nodeId,
        Span<int> lastObservedSequences,
        Span<MetricRecord> destination,
        ref ushort cursorSlotIndex
    )
    {
        int limit = Math.Min(slotCount, MaxSupportedSlots);

        Debug.Assert(slots != null, "Slots pointer cannot be null.");
        Debug.Assert(!destination.IsEmpty, "Destination span cannot be empty.");
        Debug.Assert(slotCount > 0, "Slot count must be greater than zero.");
        Debug.Assert(
            lastObservedSequences.Length >= limit,
            "Last observed sequences span length must cover all slots up to limit."
        );

        if (
            slots == null
            || destination.IsEmpty
            || slotCount <= 0
            || lastObservedSequences.Length < limit
        )
            return 0;

        int written = 0;
        ushort curr = cursorSlotIndex;

        while (curr < limit && written < destination.Length)
        {
            DoubleBufferedSlot* slot = slots + curr;
            int seq = Volatile.Read(ref slot->Sequence);

            // Valid, committed, and mutated since last observed pass
            if (Volatile.Read(ref slot->ActiveIndex) >= 0 && seq != lastObservedSequences[curr])
            {
                if (TryRead(slot, out MetricSnapshotFrame frame) && frame.MetricTypeId != 0)
                {
                    lastObservedSequences[curr] = seq;
                    destination[written++] = new MetricRecord(nodeId, frame.MetricTypeId, frame);
                }
            }

            curr++;
        }

        cursorSlotIndex = (curr >= limit) ? (ushort)0 : curr;
        return written;
    }

    /// <summary>
    /// Zero-copy sweep delivering active frames directly via a managed function pointer callback.
    /// </summary>
    public static int SweepAllDirect(
        DoubleBufferedSlot* slots,
        int slotCount,
        ushort nodeId,
        delegate* <ushort, uint, in MetricSnapshotFrame, void*, void> visitor,
        void* context = null
    )
    {
        Debug.Assert(slots != null, "Slots pointer cannot be null.");
        Debug.Assert(slotCount > 0, "Slot count must be greater than zero.");
        Debug.Assert(visitor != null, "Visitor function pointer cannot be null.");

        if (slots == null || slotCount <= 0 || visitor == null)
            return 0;

        int emitted = 0;
        int limit = Math.Min(slotCount, MaxSupportedSlots);

        for (int slotIdx = 0; slotIdx < limit; slotIdx++)
        {
            DoubleBufferedSlot* slot = slots + slotIdx;
            if (Volatile.Read(ref slot->ActiveIndex) >= 0)
            {
                if (
                    TryRead(slot, out MetricSnapshotFrame localFrame)
                    && localFrame.MetricTypeId != 0
                )
                {
                    visitor(nodeId, localFrame.MetricTypeId, in localFrame, context);
                    emitted++;
                }
            }
        }

        return emitted;
    }

    /// <summary>
    /// Zero-copy sweep delivering active frames directly via an unmanaged function pointer callback.
    /// </summary>
    public static int SweepAllDirect(
        DoubleBufferedSlot* slots,
        int slotCount,
        ushort nodeId,
        delegate* unmanaged<ushort, uint, in MetricSnapshotFrame, void*, void> visitor,
        void* context = null
    )
    {
        Debug.Assert(slots != null, "Slots pointer cannot be null.");
        Debug.Assert(slotCount > 0, "Slot count must be greater than zero.");
        Debug.Assert(visitor != null, "Visitor function pointer cannot be null.");

        if (slots == null || slotCount <= 0 || visitor == null)
            return 0;

        int emitted = 0;
        int limit = Math.Min(slotCount, MaxSupportedSlots);

        for (int slotIdx = 0; slotIdx < limit; slotIdx++)
        {
            DoubleBufferedSlot* slot = slots + slotIdx;
            if (Volatile.Read(ref slot->ActiveIndex) >= 0)
            {
                if (
                    TryRead(slot, out MetricSnapshotFrame localFrame)
                    && localFrame.MetricTypeId != 0
                )
                {
                    visitor(nodeId, localFrame.MetricTypeId, in localFrame, context);
                    emitted++;
                }
            }
        }

        return emitted;
    }

    /// <summary>
    /// Scans the slab up to slotCount and populates the destination with all active MetricTypeIds.
    /// Does not copy 80-byte frames, executing cleanly across L1 cache.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetActiveMetricTypeIds(
        DoubleBufferedSlot* slots,
        int slotCount,
        Span<uint> destination
    )
    {
        if (slots == null || destination.IsEmpty || slotCount <= 0)
            return 0;

        int written = 0;
        int limit = Math.Min(slotCount, MaxSupportedSlots);

        for (int i = 0; i < limit && written < destination.Length; i++)
        {
            DoubleBufferedSlot* slot = slots + i;
            int active = Volatile.Read(ref slot->ActiveIndex);

            if (active >= 0)
            {
                MetricSnapshotFrame* activeBuf = (active == 1) ? &slot->BufferB : &slot->BufferA;
                uint typeId = activeBuf->MetricTypeId;

                if (typeId != 0)
                {
                    destination[written++] = typeId;
                }
            }
        }

        return written;
    }

    /// <summary>
    /// Copies an 80-byte MetricSnapshotFrame using 128-bit SIMD vector registers (5 x 16-byte stores).
    /// Both BufferA (offset 16) and BufferB (offset 112) are strictly 16-byte aligned.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CopyFrame(MetricSnapshotFrame* source, MetricSnapshotFrame* destination)
    {
        Debug.Assert(source != null, "Source frame pointer cannot be null.");
        Debug.Assert(destination != null, "Destination frame pointer cannot be null.");

        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<byte>* src = (Vector128<byte>*)source;
            Vector128<byte>* dst = (Vector128<byte>*)destination;

            // 80 bytes = 5 x 16-byte vector loads and unaligned stores (safe for stack destinations)
            dst[0] = src[0];
            dst[1] = src[1];
            dst[2] = src[2];
            dst[3] = src[3];
            dst[4] = src[4];
        }
        else
        {
            ulong* src = (ulong*)source;
            ulong* dst = (ulong*)destination;

            dst[0] = src[0];
            dst[1] = src[1];
            dst[2] = src[2];
            dst[3] = src[3];
            dst[4] = src[4];
            dst[5] = src[5];
            dst[6] = src[6];
            dst[7] = src[7];
            dst[8] = src[8];
            dst[9] = src[9];
        }
    }
}
