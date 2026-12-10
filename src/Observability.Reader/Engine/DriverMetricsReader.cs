using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using Observability.Core.Egress;
using Observability.Reader.Client;
using Observability.Reader.Filtering;

namespace Observability.Reader.Engine;

public static unsafe class DriverMetricsReader
{
    public const int DefaultMaxRetries = 16;
    public const int MaxDrivers = 64;

    /// <summary>
    /// Reads a consistent snapshot of an isolated driver metrics slot using optimistic seqlock barriers.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryRead(
        EgressDriverMetrics* slot,
        out EgressDriverMetrics snapshot,
        int maxRetries = DefaultMaxRetries
    )
    {
        Unsafe.SkipInit(out snapshot);

        if (slot == null)
            return false;

        for (int retry = 0; retry < maxRetries; retry++)
        {
            uint v1 = Volatile.Read(ref slot->Version);

            // Odd version indicates sweeper/worker update in progress
            if ((v1 & 1) != 0)
            {
                Thread.SpinWait(1 << Math.Min(retry, 5));
                continue;
            }

            // Acquire barrier: ensure version load does not reorder after payload copy
            Thread.MemoryBarrier();

            fixed (EgressDriverMetrics* dst = &snapshot)
            {
                Copy64Bytes(slot, dst);
            }

            // Barrier: ensure the copy finishes before reading a final version
            Thread.MemoryBarrier();

            uint v2 = Volatile.Read(ref slot->Version);

            if (v1 == v2)
            {
                // Slot must have an assigned driver type
                return snapshot.DriverTypeId != 0;
            }

            Thread.SpinWait(1 << Math.Min(retry, 5));
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadSlot(
        EgressDriverMetrics* slots,
        int slotCount,
        ushort driverId,
        out EgressDriverMetrics snapshot
    )
    {
        Unsafe.SkipInit(out snapshot);

        if (slots == null || driverId >= (uint)slotCount)
            return false;

        return TryRead(slots + driverId, out snapshot);
    }

    /// <summary>
    /// Sweeps active drivers on a node into a destination buffer with filtering.
    /// </summary>
    public static int SweepBatch(
        EgressDriverMetrics* slots,
        int slotCount,
        ushort nodeId,
        Span<DriverMetricRecord> destination,
        in DriverMetricFilterDescriptor filter,
        ref ushort cursorDriverId
    )
    {
        if (slots == null || destination.IsEmpty || slotCount <= 0)
            return 0;

        int written = 0;
        int limit = Math.Min(slotCount, MaxDrivers);
        ushort curr = cursorDriverId;

        while (curr < limit && written < destination.Length)
        {
            EgressDriverMetrics* slot = slots + curr;

            // Fast-path: Unregistered slots have DriverTypeId == 0
            if (Volatile.Read(ref slot->DriverTypeId) != 0)
            {
                if (TryRead(slot, out EgressDriverMetrics snapshot))
                {
                    if (filter.Matches(in snapshot, nodeId, curr))
                    {
                        destination[written++] = new DriverMetricRecord(
                            nodeId,
                            curr,
                            snapshot.DriverTypeId,
                            snapshot
                        );
                    }
                }
            }

            curr++;
        }

        cursorDriverId = (curr >= limit) ? (ushort)0 : curr;
        return written;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetActiveDriverIds(
        EgressDriverMetrics* slots,
        int slotCount,
        Span<ushort> destination
    )
    {
        if (slots == null || destination.IsEmpty || slotCount <= 0)
            return 0;

        int written = 0;
        int limit = Math.Min(slotCount, MaxDrivers);

        for (ushort i = 0; i < limit && written < destination.Length; i++)
        {
            if (Volatile.Read(ref (slots + i)->DriverTypeId) != 0)
            {
                destination[written++] = i;
            }
        }

        return written;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Copy64Bytes(void* source, void* destination)
    {
        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<byte>* src = (Vector256<byte>*)source;
            Vector256<byte>* dst = (Vector256<byte>*)destination;
            dst[0] = src[0];
            dst[1] = src[1];
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            Vector128<byte>* src = (Vector128<byte>*)source;
            Vector128<byte>* dst = (Vector128<byte>*)destination;
            dst[0] = src[0];
            dst[1] = src[1];
            dst[2] = src[2];
            dst[3] = src[3];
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
        }
    }
}
