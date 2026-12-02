using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core.Events;
using Observability.Core.Metrics;
using Observability.Core.Protocol;

namespace Observability.Runtime.Egress.Drivers;

/// <summary>
/// Unmanaged C-ABI function pointer table (VTable) defining synchronous callback hooks for an egress driver sink.
/// </summary>
/// <remarks>
/// <para>
/// <b>Dispatch Threading Model:</b> <br/>
/// <see cref="PushEvents"/>, <see cref="PushMetrics"/>, and <see cref="Flush"/> are invoked synchronously
/// on the dedicated Egress aggregator daemon sweeper thread. Callbacks must remain strictly non-blocking
/// (e.g., fast memory blits or lock-free SPSC enqueueing) to avoid stalling ingestion across sibling drivers.
/// </para>
/// <para>
/// <b>Lifecycle Threading Model:</b> <br/>
/// <see cref="Start"/> and <see cref="Stop"/> are executed under the registry's lifecycle coordination lock.
/// Active drivers manage background worker threads internally, whereas passive drivers (e.g. shared-memory stores)
/// can leave these pointers as <see langword="null"/>.
/// </para>
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
[method: MethodImpl(MethodImplOptions.AggressiveInlining)]
public unsafe struct EgressDriverVTable(
    delegate* <void*, ObservabilityBatchHeader*, EventEnvelope*, int, int> pushEvents,
    delegate* <void*, ObservabilityBatchHeader*, MetricSnapshotFrame*, int, int> pushMetrics,
    delegate* <void*, int> flush,
    delegate* <void*, int> start = null,
    delegate* <void*, void> stop = null
)
{
    /// <summary>
    /// Nominal return code signifying successful callback execution without faults.
    /// </summary>
    public const int Success = 0;

    /// <summary>
    /// Pushes a batch of contiguous <see cref="EventEnvelope"/> records to the driver.
    /// </summary>
    /// <remarks>
    /// <b>Parameters:</b>
    /// <list type="bullet">
    ///   <item>
    ///     <term><c>void* context</c></term>
    ///     <description>Opaque driver state pointer registered in the driver slot (unmanaged state struct or <see cref="GCHandle"/> pointer).</description>
    ///   </item>
    ///   <item>
    ///     <term><c>ObservabilityBatchHeader* header</c></term>
    ///     <description>Inbound batch descriptor containing route mask, payload kind, and batch-level sequence metadata.</description>
    ///   </item>
    ///   <item>
    ///     <term><c>EventEnvelope* envelopes</c></term>
    ///     <description>Pointer to the first 32-byte event record in the contiguous batch buffer.</description>
    ///   </item>
    ///   <item>
    ///     <term><c>int count</c></term>
    ///     <description>Total number of valid <see cref="EventEnvelope"/> records in the buffer.</description>
    ///   </item>
    /// </list>
    /// <b>Returns:</b> <br/>
    /// <see cref="Success"/> (0) on nominal ingestion; any non-zero value is treated as a driver fault,
    /// triggering consecutive failure counters and potential circuit-breaker eviction.
    /// </remarks>
    public delegate* <void*, ObservabilityBatchHeader*, EventEnvelope*, int, int> PushEvents =
        pushEvents;

    /// <summary>
    /// Pushes a batch of contiguous <see cref="MetricSnapshotFrame"/> records to the driver.
    /// </summary>
    /// <remarks>
    /// <b>Parameters:</b>
    /// <list type="bullet">
    ///   <item>
    ///     <term><c>void* context</c></term>
    ///     <description>Opaque driver state pointer registered in the driver slot.</description>
    ///   </item>
    ///   <item>
    ///     <term><c>ObservabilityBatchHeader* header</c></term>
    ///     <description>Inbound batch descriptor containing route mask and sequence metadata.</description>
    ///   </item>
    ///   <item>
    ///     <term><c>MetricSnapshotFrame* frames</c></term>
    ///     <description>Pointer to the first frame in the contiguous metric buffer.</description>
    ///   </item>
    ///   <item>
    ///     <term><c>int count</c></term>
    ///     <description>Total number of valid <see cref="MetricSnapshotFrame"/> records in the buffer.</description>
    ///   </item>
    /// </list>
    /// <b>Returns:</b> <br/>
    /// <see cref="Success"/> (0) on nominal ingestion; any non-zero value records a driver fault.
    /// </remarks>
    public delegate* <
        void*,
        ObservabilityBatchHeader*,
        MetricSnapshotFrame*,
        int,
        int> PushMetrics = pushMetrics;

    /// <summary>
    /// Prompts the driver to flush in-memory staging buffers or rotate active slabs to its underlying transport/worker.
    /// </summary>
    /// <remarks>
    /// <b>Parameters:</b>
    /// <list type="bullet">
    ///   <item>
    ///     <term><c>void* context</c></term>
    ///     <description>Opaque driver state pointer registered in the driver slot.</description>
    ///   </item>
    /// </list>
    /// <b>Returns:</b> <br/>
    /// <see cref="Success"/> (0) if buffers were flushed or were clean; non-zero indicates an internal flush fault.
    /// </remarks>
    public delegate* <void*, int> Flush = flush;

    /// <summary>
    /// Prompts an active driver to initialize network transports and spawn background worker threads.
    /// </summary>
    /// <remarks>
    /// May be left <see langword="null"/> for passive drivers that execute entirely synchronously
    /// on the caller thread. Invoked during host boot or automatically upon late registration.
    /// <para>
    /// <b>Parameters:</b>
    /// <list type="bullet">
    ///   <item>
    ///     <term><c>void* context</c></term>
    ///     <description>Opaque driver state pointer registered in the driver slot.</description>
    ///   </item>
    /// </list>
    /// <b>Returns:</b> <br/>
    /// <see cref="Success"/> (0) on successful startup; non-zero cancels host startup or trips slot failure.
    /// </para>
    /// </remarks>
    public delegate* <void*, int> Start = start;

    /// <summary>
    /// Signals background worker threads to exit, drains pending queue items, and joins the threads.
    /// </summary>
    /// <remarks>
    /// May be left <see langword="null"/> for passive drivers. This call must remain strictly synchronous:
    /// when the function returns, all background threads associated with the driver must be fully joined,
    /// guaranteeing no concurrent accesses occur while memory slabs are deallocated.
    /// <para>
    /// <b>Parameters:</b>
    /// <list type="bullet">
    ///   <item>
    ///     <term><c>void* context</c></term>
    ///     <description>Opaque driver state pointer registered in the driver slot.</description>
    ///   </item>
    /// </list>
    /// </para>
    /// </remarks>
    public delegate* <void*, void> Stop = stop;

    /// <summary>
    /// Returns an uninitialized, empty VTable instance with all function pointers set to <see langword="null"/>.
    /// </summary>
    public static EgressDriverVTable Empty => default;
}
