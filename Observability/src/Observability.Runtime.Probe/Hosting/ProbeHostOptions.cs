using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core;

namespace Observability.Runtime.Probe.Hosting;

/// <summary>
/// Immutable, unmanaged configuration governing the Probe host, its ring geometry,
/// dynamic metric capacity, and background aggregator daemon.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public readonly struct ProbeHostOptions()
{
    public const int DefaultHighwayCount = 1;
    public const int DefaultRingCapacity = 4096;
    public const int DefaultOutOfBandRingCapacity = 16384;
    public const int DefaultMetricRegistryCapacity = ProbeConstants.DefaultMetricRegistryCapacity;
    public const long DefaultOutOfBandRingByteCapacity =
        ProbeConstants.DefaultOutOfBandRingByteCapacity;
    public const ushort DefaultNodeId = ProbeConstants.DefaultNodeId;

    public const int DefaultMaxBatchEnvelopes = 1024;
    public const int DefaultMaxBatchMetrics = 512;
    public const int DefaultFlushIntervalMs = 20;
    public const int DefaultMetricHeartbeatIntervalSweeps = 250;
    public const int DefaultShutdownTimeoutMs = 3000;
    public const ThreadPriority DefaultDaemonThreadPriority = ThreadPriority.BelowNormal;
    public const DiagnosticLevel DefaultInitialLevel = DiagnosticLevel.Info;

    #region Topology & Memory Geometry

    /// <summary>
    /// Gets the number of dedicated Single-Producer Single-Consumer (SPSC) highway lanes to allocate.
    /// Typically partitioned 1:1 with CPU-pinned worker threads to guarantee lock-free isolation.
    /// </summary>
    public byte HighwayCount { get; init; } = DefaultHighwayCount;

    /// <summary>
    /// Gets the slot capacity for each dedicated highway SPSC ring buffer.
    /// Must be a power of two greater than or equal to 64 for fast bitwise wrap-around indexing.
    /// </summary>
    public int RingCapacity { get; init; } = DefaultRingCapacity;

    /// <summary>
    /// Gets the slot capacity for the shared out-of-band (OOB) Bounded MPSC ring buffer
    /// used by auxiliary or unpinned threads. Must be a power of two greater than or equal to 64.
    /// </summary>
    public int OutOfBandRingCapacity { get; init; } = DefaultOutOfBandRingCapacity;

    /// <summary>
    /// Gets the maximum number of distinct unmanaged metric slots available for concurrent leasing in the dynamic slab registry.
    /// </summary>
    public int MetricRegistryCapacity { get; init; } = DefaultMetricRegistryCapacity;

    /// <summary>
    /// Legacy byte allocation for mirrored MPSC rings. Maintained for backwards compatibility;
    /// prefer <see cref="OutOfBandRingCapacity"/> for element-indexed Bounded MPSC rings.
    /// </summary>
    public long OutOfBandRingByteCapacity { get; init; } = DefaultOutOfBandRingByteCapacity;

    /// <summary>
    /// Gets the logical identifier for this telemetry probe node within a multi-node subprocess topology or IPC fabric.
    /// </summary>
    public ushort NodeId { get; init; } = DefaultNodeId;

    #endregion

    #region Aggregator Daemon

    /// <summary>
    /// Maximum number of EventEnvelopes to drain into the scratchpad per sweep.
    /// </summary>
    public int MaxBatchEnvelopes { get; init; } = DefaultMaxBatchEnvelopes;

    /// <summary>
    /// Maximum number of MetricSnapshotFrames to pack into the scratchpad per sweep.
    /// </summary>
    public int MaxBatchMetrics { get; init; } = DefaultMaxBatchMetrics;

    /// <summary>
    /// Aggregator sweep cadence in milliseconds (20ms = 50Hz, 10ms = 100Hz).
    /// </summary>
    public int FlushIntervalMs { get; init; } = DefaultFlushIntervalMs;

    /// <summary>
    /// Cadence in sweeps at which unchanged active metric slots are periodically re-emitted as a heartbeat baseline.
    /// Defaults to 250 sweeps (~5 seconds at 20ms cadence). Set to 0 to emit strictly upon mutation.
    /// </summary>
    public int MetricHeartbeatIntervalSweeps { get; init; } = DefaultMetricHeartbeatIntervalSweeps;

    /// <summary>
    /// Maximum duration in milliseconds to wait for the background aggregator daemon thread
    /// to complete its terminal drain sweep during host disposal before triggering fail-fast abort.
    /// </summary>
    public int ShutdownTimeoutMs { get; init; } = DefaultShutdownTimeoutMs;

    /// <summary>
    /// Operating system thread priority assigned to the background aggregator daemon worker.
    /// Defaults to <see cref="ThreadPriority.BelowNormal"/> to avoid starving primary simulation and rendering threads.
    /// </summary>
    public ThreadPriority DaemonThreadPriority { get; init; } = DefaultDaemonThreadPriority;

    /// <summary>
    /// Initial diagnostic logging threshold applied globally in the node on startup.
    /// </summary>
    public DiagnosticLevel InitialLevel { get; init; } = DefaultInitialLevel;

    /// <summary>
    /// Indicates whether the aggregator daemon leases a persistent metric slot to emit its own
    /// health and throughput metrics (<see cref="Observability.Probe.Primitives.ProbeDaemonMetric"/>, 0x0013).
    /// Defaults to <c>false</c> to maintain zero-work quiescence during idle sweeps.
    /// </summary>
    public bool EnableDaemonMetrics { get; init; } = false;

    #endregion

    public static readonly ProbeHostOptions Default = new();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Validate()
    {
        if (HighwayCount == 0)
            ThrowOutOfRange(nameof(HighwayCount), "Node must have at least 1 highway lane.");

        if (RingCapacity < 64 || !BitOperations.IsPow2(RingCapacity))
            ThrowOutOfRange(nameof(RingCapacity), "Ring capacity must be a power of two >= 64.");

        if (OutOfBandRingCapacity < 64 || !BitOperations.IsPow2(OutOfBandRingCapacity))
            ThrowOutOfRange(
                nameof(OutOfBandRingCapacity),
                "OOB ring capacity must be a power of two >= 64."
            );

        if (MetricRegistryCapacity <= 0)
            ThrowOutOfRange(
                nameof(MetricRegistryCapacity),
                "Metric registry capacity must be positive."
            );

        if (OutOfBandRingByteCapacity < 4096)
            ThrowOutOfRange(
                nameof(OutOfBandRingByteCapacity),
                "OOB ring byte capacity must be >= 4KB."
            );

        if (MaxBatchEnvelopes <= 0)
            ThrowOutOfRange(nameof(MaxBatchEnvelopes), "Max batch envelopes must be positive.");

        if (MaxBatchMetrics <= 0)
            ThrowOutOfRange(nameof(MaxBatchMetrics), "Max batch metrics must be positive.");

        if (FlushIntervalMs < 0)
            ThrowOutOfRange(nameof(FlushIntervalMs), "Flush interval cannot be negative.");

        if (MetricHeartbeatIntervalSweeps < 0)
            ThrowOutOfRange(
                nameof(MetricHeartbeatIntervalSweeps),
                "Heartbeat interval sweeps cannot be negative."
            );

        if (ShutdownTimeoutMs <= 0)
            ThrowOutOfRange(nameof(ShutdownTimeoutMs), "Shutdown timeout must be positive.");

        if (DaemonThreadPriority is < ThreadPriority.Lowest or > ThreadPriority.Highest)
            ThrowOutOfRange(
                nameof(DaemonThreadPriority),
                "Invalid daemon thread priority specified."
            );
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowOutOfRange(string name, string message) =>
        throw new ArgumentOutOfRangeException(name, message);
}
