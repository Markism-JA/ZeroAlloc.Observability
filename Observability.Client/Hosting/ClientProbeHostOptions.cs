using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Observability.Client.Hosting;

/// <summary>
/// Immutable, unmanaged configuration governing the client observability host,
/// its mirrored ring geometry, circular flight recorder, background harvester daemon, and optional file output.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public readonly struct ClientProbeHostOptions()
{
    public const ushort DefaultClientId = 0;
    public const byte DefaultHighwayCount = 2; // e.g. Lane 0 = Simulation, Lane 1 = Network Transport
    public const int DefaultHighwayRingCapacity = 64 * 1024; // 64 KB per SPSC lane
    public const int DefaultOutOfBandRingCapacity = 128 * 1024; // 128 KB shared MPSC ring
    public const int DefaultMetricRegistryCapacity = 256;

    public const int DefaultCircularWindowCapacity = 2048; // Flight recorder depth (items)
    public const int DefaultMaxBatchFrames = 64;
    public const int DefaultFlushIntervalMs = 10;
    public const int DefaultShutdownTimeoutMs = 2000;
    public const ThreadPriority DefaultDaemonThreadPriority = ThreadPriority.Normal;
    public const DiagnosticLevel DefaultInitialLevel = DiagnosticLevel.Info;

    #region Topology & Memory Geometry

    /// <summary>
    /// Logical client session or node identifier.
    /// </summary>
    public ushort ClientId { get; init; } = DefaultClientId;

    /// <summary>
    /// Number of dedicated SPSC highway lanes (1:1 with pinned engine/worker threads).
    /// </summary>
    public byte HighwayCount { get; init; } = DefaultHighwayCount;

    /// <summary>
    /// Byte capacity for each dedicated highway Mirrored SPSC ring buffer.
    /// Must be a power of two greater than or equal to 4096.
    /// </summary>
    public int HighwayRingCapacity { get; init; } = DefaultHighwayRingCapacity;

    /// <summary>
    /// Byte capacity for the shared Out-of-Band (OOB) Mirrored MPSC ring buffer.
    /// Must be a power of two greater than or equal to 4096.
    /// </summary>
    public int OutOfBandRingCapacity { get; init; } = DefaultOutOfBandRingCapacity;

    /// <summary>
    /// Maximum distinct unmanaged metric slots available for concurrent Seqlock leasing.
    /// </summary>
    public int MetricRegistryCapacity { get; init; } = DefaultMetricRegistryCapacity;

    #endregion

    #region Sinks & Flight Recorder

    /// <summary>
    /// Whether to bind the NativeCircularWindow flight recorder for lock-free Unity UI inspection.
    /// </summary>
    public bool EnableCircularWindow { get; init; } = true;

    /// <summary>
    /// Number of recent log items retained in the unmanaged circular flight recorder.
    /// Must be a power of two >= 64.
    /// </summary>
    public int CircularWindowCapacity { get; init; } = DefaultCircularWindowCapacity;

    /// <summary>
    /// When non-empty, automatically instantiates and registers a buffered native file sink writing to this path.
    /// </summary>
    public string? FileLogPath { get; init; } = null;

    /// <summary>
    /// Staging buffer size in bytes for the native file sink before flushing to OS disk cache.
    /// </summary>
    public int FileSinkBufferCapacity { get; init; } = 64 * 1024;

    #endregion

    #region Aggregator Daemon

    /// <summary>
    /// Maximum event frames pulled from each ring per sweep loop.
    /// </summary>
    public int MaxBatchFrames { get; init; } = DefaultMaxBatchFrames;

    /// <summary>
    /// Harvester sweep cadence in milliseconds (10ms = 100Hz).
    /// </summary>
    public int FlushIntervalMs { get; init; } = DefaultFlushIntervalMs;

    /// <summary>
    /// Maximum milliseconds to wait for the aggregator daemon thread to complete terminal sweep on shutdown.
    /// </summary>
    public int ShutdownTimeoutMs { get; init; } = DefaultShutdownTimeoutMs;

    /// <summary>
    /// OS thread priority for the aggregator daemon worker.
    /// </summary>
    public ThreadPriority DaemonThreadPriority { get; init; } = DefaultDaemonThreadPriority;

    /// <summary>
    /// Initial diagnostic logging threshold applied globally on startup.
    /// </summary>
    public DiagnosticLevel InitialLevel { get; init; } = DefaultInitialLevel;

    #endregion

    public static readonly ClientProbeHostOptions Default = new();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Validate()
    {
        if (HighwayCount == 0)
            ThrowOutOfRange(nameof(HighwayCount), "Host must allocate at least 1 highway lane.");

        if (HighwayRingCapacity < 4096 || (HighwayRingCapacity & (HighwayRingCapacity - 1)) != 0)
            ThrowOutOfRange(
                nameof(HighwayRingCapacity),
                "Highway ring capacity must be a power of two >= 4096."
            );

        if (
            OutOfBandRingCapacity < 4096
            || (OutOfBandRingCapacity & (OutOfBandRingCapacity - 1)) != 0
        )
            ThrowOutOfRange(
                nameof(OutOfBandRingCapacity),
                "OOB ring capacity must be a power of two >= 4096."
            );

        if (MetricRegistryCapacity <= 0)
            ThrowOutOfRange(
                nameof(MetricRegistryCapacity),
                "Metric registry capacity must be positive."
            );

        if (
            EnableCircularWindow
            && (
                CircularWindowCapacity < 64
                || (CircularWindowCapacity & (CircularWindowCapacity - 1)) != 0
            )
        )
            ThrowOutOfRange(
                nameof(CircularWindowCapacity),
                "Circular window capacity must be a power of two >= 64."
            );

        if (MaxBatchFrames <= 0)
            ThrowOutOfRange(nameof(MaxBatchFrames), "Max batch frames must be positive.");

        if (FlushIntervalMs < 0)
            ThrowOutOfRange(nameof(FlushIntervalMs), "Flush interval cannot be negative.");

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
