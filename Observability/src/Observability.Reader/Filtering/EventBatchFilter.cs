using System.Runtime.CompilerServices;
using Observability.Core.Events;

namespace Observability.Reader.Filtering;

/// <summary>
/// Stateless, zero-allocation filter utility for executing two-tier filtering
/// against pre-buffered, contiguous spans of <see cref="EventEnvelope"/> records.
/// </summary>
/// <remarks>
/// <para>
/// Unlike the hot-path streaming readers (<c>EventStreamReader</c>, <c>ClusterEventStreamMultiplexer</c>)
/// which evaluate filters inline during ring buffer traversal to achieve single-pass zero-copy ingestion,
/// this utility operates strictly downstream on existing in-memory buffers (<see cref="ReadOnlySpan{T}"/>).
/// It completely decouples filter evaluation from shared memory IPC, cursor tracking, and ring window semantics.
/// </para>
/// <para>
/// <b>Intended Use Cases:</b>
/// <list type="bullet">
///   <item>
///     <term>Multi-Query Snapshot Fan-Out:</term>
///     <description>
///       Allows a consumer to drain a single large, unfiltered batch of raw events from shared memory
///       and run multiple independent queries or alert evaluations against that same buffer
///       without re-reading shared memory or causing multiple cache-line walks.
///     </description>
///   </item>
///   <item>
///     <term>Offline Replay &amp; Wire Streams:</term>
///     <description>
///       Filters batches recovered from serialized disk archives, network sockets (TCP/UDP),
///       or captured crash dumps where events arrive as contiguous byte slices rather than
///       within a live mapped circular ring.
///     </description>
///   </item>
///   <item>
///     <term>Isolated Testing &amp; Benchmarking:</term>
///     <description>
///       Enables verification and microbenchmarking of Tier 1 register bitmasks and Tier 2 semantic
///       pattern matching directly in L1 cache, isolated from shared memory mapping, POSIX shared objects,
///       or seqlock synchronization overhead.
///     </description>
///   </item>
/// </list>
/// </para>
/// </remarks>
public static unsafe class EventBatchFilter
{
    /// <summary>
    /// Filters an incoming chunk of event envelopes in a tight linear scan,
    /// applying Tier 1 hardware bitmasks followed by Tier 2 semantic grep.
    /// </summary>
    /// <param name="source">Raw batch of envelopes from the ring buffer.</param>
    /// <param name="destination">Target span receiving matching events.</param>
    /// <param name="nodeId">Logical node ID originating the batch.</param>
    /// <param name="tier1">Blittable hardware filter descriptor.</param>
    /// <param name="tier2">Semantic pattern grep descriptor.</param>
    /// <param name="formatter">Optional unmanaged C-ABI function pointer for argument rendering.</param>
    /// <returns>Count of matching events written into <paramref name="destination"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int FilterBatch(
        ReadOnlySpan<EventEnvelope> source,
        Span<EventEnvelope> destination,
        ushort nodeId,
        in EventFilterDescriptor tier1,
        in EventSemanticGrepDescriptor tier2,
        delegate* <uint, ulong, ulong, char*, int, int> formatter = null
    )
    {
        if (source.IsEmpty || destination.IsEmpty)
            return 0;

        int written = 0;
        int limit = Math.Min(source.Length, destination.Length);

        for (int i = 0; i < limit; i++)
        {
            ref readonly var env = ref source[i];

            // Tier 1: Hardware-level evaluation (pure register & pointer math)
            if (!tier1.Matches(in env, nodeId))
                continue;

            // Tier 2: Semantic argument evaluation (only executed if grep is active)
            if (tier2.IsActive && !tier2.Matches(in env, formatter))
                continue;

            destination[written++] = env;
        }

        return written;
    }

    /// <summary>
    /// Overload accepting the wrapped <see cref="EventPayloadFormatters"/> struct.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int FilterBatch(
        ReadOnlySpan<EventEnvelope> source,
        Span<EventEnvelope> destination,
        ushort nodeId,
        in EventFilterDescriptor tier1,
        in EventSemanticGrepDescriptor tier2,
        EventPayloadFormatters formatters
    ) => FilterBatch(source, destination, nodeId, in tier1, in tier2, formatters.Callback);
}
