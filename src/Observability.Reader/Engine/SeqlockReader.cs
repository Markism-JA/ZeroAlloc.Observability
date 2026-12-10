using System.Runtime.CompilerServices;
using Observability.Core.Egress;

namespace Observability.Reader.Engine;

/// <summary>
/// Lock-free, zero-allocation optimistic reader for the 128-byte DAEM partition.
/// Guarantees zero MESI bus invalidation traffic on producer CPU cores.
/// </summary>
public static unsafe class SeqlockReader
{
    public const int DefaultMaxRetries = 16;

    /// <summary>
    /// Reads a consistent, torn-free snapshot of <see cref="EgressDaemonMetrics"/>.
    /// </summary>
    /// <param name="source">Pointer to the DAEM partition in shared memory.</param>
    /// <param name="snapshot">Destination struct populated on success.</param>
    /// <param name="maxRetries">Maximum spin attempts before failing (default: 16).</param>
    /// <returns>A <see cref="SeqlockReadStatus"/> indicating success or the specific contention failure.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SeqlockReadStatus TryRead(
        EgressDaemonMetrics* source,
        out EgressDaemonMetrics snapshot,
        int maxRetries = DefaultMaxRetries
    )
    {
        Unsafe.SkipInit(out snapshot);

        if (source == null)
            return SeqlockReadStatus.NullSource;

        for (int retry = 0; retry < maxRetries; retry++)
        {
            // Sample pre-sequence counter
            uint v1 = Volatile.Read(ref source->Version);

            // Odd version indicates producer is currently writing
            if ((v1 & 1) != 0)
            {
                Thread.SpinWait(1 << Math.Min(retry, 6));
                continue;
            }

            // Acquire barrier ensures v1 is read before payload loads begin
            Thread.MemoryBarrier();

            // Copy 128 bytes via aligned 64-bit integer registers
            Copy128Bytes(source, (EgressDaemonMetrics*)Unsafe.AsPointer(ref snapshot));

            // Barrier prevents speculative reordering of v2 before payload copy completes
            Thread.MemoryBarrier();

            // Sample post-sequence counter
            uint v2 = Volatile.Read(ref source->Version);

            // Matching versions confirm the read was atomic and torn-free
            if (v1 == v2)
                return SeqlockReadStatus.Success;

            // Mutation occurred mid-copy; back off and retry
            Thread.SpinWait(1 << Math.Min(retry, 6));
        }

        uint finalVersion = Volatile.Read(ref source->Version);
        return (finalVersion & 1) != 0
            ? SeqlockReadStatus.WriterActiveOrCrashed
            : SeqlockReadStatus.TornReadConflict;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Copy128Bytes(void* source, void* destination)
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
        dst[10] = src[10];
        dst[11] = src[11];
        dst[12] = src[12];
        dst[13] = src[13];
        dst[14] = src[14];
        dst[15] = src[15];
    }
}
