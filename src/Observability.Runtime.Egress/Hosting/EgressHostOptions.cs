using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core.Egress;
using Platform.CorePinning;

namespace Observability.Runtime.Egress.Hosting;

/// <summary>
/// Immutable, unmanaged configuration specification governing the memory layout,
/// ring buffers, background daemon scheduler, and shared memory partitions of <see cref="EgressHost"/>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public readonly record struct EgressHostOptions()
{
    #region Default Constants
    public const string DefaultSegmentPrefix = MemDefaults.DefaultSegmentPrefix;
    public const ushort DefaultNodeId = 0;
    public const int DefaultInboundPortCount = 1;
    public const int DefaultInboundRingCapacity = 4096;
    public const int DefaultMaxDriverSlots = 64;
    public const int DefaultFlushIntervalMs = 20;
    public const int DefaultTelemetryEventCapacity = 16384;
    public const int DefaultDaemonEventCapacity = 256;
    public const ThreadPriority DefaultThreadPriority = ThreadPriority.AboveNormal;
    public const int DefaultShmTimeoutSeconds = 5;

    #endregion

    #region Topology & Identification

    /// <summary>
    /// Gets the logical cluster node identifier for this egress host instance.
    /// Used for address filtering and remote diagnostics routing.
    /// Defaults to <c>0</c>.
    /// </summary>
    public ushort NodeId { get; init; } = DefaultNodeId;

    /// <summary>
    /// Explicit segment name override for the shared memory file in /dev/shm.
    /// If null or empty, defaults to the format: "observability_telemetry_node{NodeId}".
    /// </summary>
    public string? SegmentName { get; init; } = null;

    /// <summary>
    /// Optional filesystem path to back the shared memory session with a persistent disk file
    /// instead of volatile RAM (/dev/shm).
    /// When null (default), uses POSIX shared memory (/dev/shm on Linux) or named mapping (Windows).
    /// When specified, maps a pre-allocated disk file for deterministic testing or flight recording.
    /// </summary>
    public string? PersistentFilePath { get; init; } = null;

    /// <summary>
    /// When true and <see cref="PersistentFilePath"/> is configured, invokes a synchronous OS disk flush
    /// (fdatasync / FlushFileBuffers) upon stopping the host.
    /// Defaults to <c>true</c>.
    /// </summary>
    public bool FlushDiskOnStop { get; init; } = true;

    /// <summary>
    /// Resolves the canonical shared memory segment name for this host.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public string ResolveSegmentName() =>
        string.IsNullOrEmpty(SegmentName) ? $"{DefaultSegmentPrefix}{NodeId}" : SegmentName;

    #endregion

    #region Ingestion Rings (SPSC)

    /// <summary>
    /// Gets the number of dedicated inbound ports (lanes) allocated for partitioned ingestion.
    /// Must be mapped 1:1 with producer threads to preserve wait-free SPSC concurrency semantics.
    /// Valid range: 1 to 64. Defaults to <c>1</c>.
    /// </summary>
    public int InboundPortCount { get; init; } = DefaultInboundPortCount;

    /// <summary>
    /// Gets the slot capacity for each inbound SPSC ring buffer.
    /// Must be a power of two to allow single-instruction bitwise wrap-around masking (<c>cursor &amp; mask</c>).
    /// Valid range: 64 to 1,048,576. Defaults to <c>4096</c>.
    /// </summary>
    public int InboundRingCapacity { get; init; } = DefaultInboundRingCapacity;

    #endregion

    #region Driver Pipeline & Scheduler

    /// <summary>
    /// Gets the maximum number of unmanaged driver sink slots available for concurrent registration in the egress pipeline.
    /// Valid range: 1 to 64 (limited by the 64-bit driver route mask). Defaults to <c>64</c>.
    /// </summary>
    public int MaxDriverSlots { get; init; } = DefaultMaxDriverSlots;

    /// <summary>
    /// Gets the background aggregator daemon sweep cadence in milliseconds.
    /// Determines the polling frequency for draining inbound rings, advancing epochs, and calling driver flushes.
    /// Setting this to <c>0</c> flushes immediately whenever batches are drained.
    /// Defaults to <c>20</c> ms.
    /// </summary>
    public int FlushIntervalMs { get; init; } = DefaultFlushIntervalMs;

    /// <summary>
    /// Gets the CPU core pinning and affinity policy applied to the background egress daemon thread.
    /// Defaults to <see cref="AffinityMode.Disabled"/>.
    /// </summary>
    public AffinityConfig Affinity { get; init; } = default;

    /// <summary>
    /// Gets the OS scheduling priority assigned to the background egress daemon worker thread.
    /// Defaults to <see cref="ThreadPriority.AboveNormal"/>.
    /// </summary>
    public ThreadPriority ThreadPriority { get; init; } = DefaultThreadPriority;

    #endregion

    #region Shared Memory Partition Layout (/dev/shm)

    /// <summary>
    /// Gets the maximum slot capacity for the contiguous telemetry event circular window (<c>EVNT</c> partition).
    /// Stores the high-frequency incoming binary event stream from all engine subsystems.
    /// Must be a power of two between 64 and 1,048,576. Defaults to <c>16,384</c> slots (~1.3 MB).
    /// </summary>
    public int TelemetryEventCapacity { get; init; } = DefaultTelemetryEventCapacity;

    /// <summary>
    /// Gets the maximum slot capacity for the dedicated daemon diagnostic and lifecycle event ring (<c>DEVT</c> partition).
    /// Isolates low-frequency egress internal events, circuit-breaker trips, and driver faults from gameplay telemetry.
    /// Must be a power of two between 32 and 65,536. Defaults to <c>256</c> slots (~16 KB).
    /// </summary>
    public int DaemonEventCapacity { get; init; } = DefaultDaemonEventCapacity;

    /// <summary>
    /// Gets the maximum timeout in seconds allowed for acquiring or initializing the shared memory segment before failing fast.
    /// Defaults to <c>5</c> seconds.
    /// </summary>
    public int ShmTimeoutSeconds { get; init; } = DefaultShmTimeoutSeconds;

    #endregion

    /// <summary>
    /// Gets a default, pre-configured <see cref="EgressHostOptions"/> instance populated with standard baseline engine values.
    /// </summary>
    public static readonly EgressHostOptions Default = new();

    #region Validation

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Validate()
    {
        if (InboundPortCount is <= 0 or > 64)
            ThrowOutOfRange(
                nameof(InboundPortCount),
                "Inbound port count must be between 1 and 64."
            );

        if (InboundRingCapacity < 64 || !BitOperations.IsPow2(InboundRingCapacity))
            ThrowOutOfRange(
                nameof(InboundRingCapacity),
                "Ring capacity must be a power of two >= 64."
            );

        if (MaxDriverSlots is <= 0 or > 64)
            ThrowOutOfRange(nameof(MaxDriverSlots), "Max driver slots must be between 1 and 64.");

        if (FlushIntervalMs < 0)
            ThrowOutOfRange(nameof(FlushIntervalMs), "Flush interval cannot be negative.");

        if (
            TelemetryEventCapacity < 64
            || TelemetryEventCapacity > 1_048_576
            || !BitOperations.IsPow2(TelemetryEventCapacity)
        )
            ThrowOutOfRange(
                nameof(TelemetryEventCapacity),
                "Telemetry event capacity must be a power of two between 64 and 1,048,576."
            );

        if (
            DaemonEventCapacity < 32
            || DaemonEventCapacity > 65_536
            || !BitOperations.IsPow2(DaemonEventCapacity)
        )
            ThrowOutOfRange(
                nameof(DaemonEventCapacity),
                "Daemon event capacity must be a power of two between 32 and 65,536."
            );

        if (ShmTimeoutSeconds <= 0)
            ThrowOutOfRange(
                nameof(ShmTimeoutSeconds),
                "Shared memory timeout must be greater than zero."
            );

        if (PersistentFilePath != null && string.IsNullOrWhiteSpace(PersistentFilePath))
            ThrowOutOfRange(
                nameof(PersistentFilePath),
                "Persistent file path cannot be empty or whitespace."
            );
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowOutOfRange(string name, string message) =>
        throw new ArgumentOutOfRangeException(name, message);

    #endregion
}
