using System.Runtime.CompilerServices;
using Observability.Runtime.Egress.Drivers;
using Observability.Runtime.Egress.Hosting;
using Observability.Runtime.Egress.Sink;
using Platform.Time;

namespace Observability.Runtime.Egress;

/// <summary>
/// Root lifecycle orchestrator for the telemetry egress fan-out pipeline.
/// Manages multi-port lane partitioning, background sweep scheduling, and unmanaged driver dispatch.
/// </summary>
public sealed unsafe class EgressBootstrapper(EgressHost host) : IDisposable
{
    private int _isDisposed;

    /// <summary>
    /// Gets the logical node identifier for this egress host instance.
    /// </summary>
    public ushort NodeId => host.NodeId;

    /// <summary>
    /// Gets the underlying host runtime instance.
    /// </summary>
    public EgressHost Host => host;

    /// <summary>
    /// Gets the primary ingress sink for default or single-producer execution (Port 0).
    /// </summary>
    public UnmanagedEgressIngestSink IngestSink => host.IngestSink;

    /// <summary>
    /// Gets the total configured inbound ports (lanes) allocated on the host.
    /// </summary>
    public int InboundPortCount => host.Options.InboundPortCount;

    /// <summary>
    /// Registry for registering and unregistering egress driver sinks.
    /// </summary>
    public EgressDriverRegistry Registry => host.Registry;

    /// <summary>
    /// Gets the active configuration options governing the underlying host.
    /// </summary>
    public EgressHostOptions Options => host.Options;

    /// <summary>
    /// Gets the active shared mem-mapped segment name backing this egress host.
    /// </summary>
    public string SegmentName => host.Options.ResolveSegmentName();

    /// <summary>
    /// Indicates whether the background aggregator daemon is actively sweeping.
    /// </summary>
    public bool IsRunning => host.IsRunning;

    /// <summary>
    /// Leases an isolated 16-byte unmanaged ingestion sink for a dedicated worker thread or lane.
    /// Guaranteed strictly Single-Producer Single-Consumer when partitioned 1:1 with caller threads.
    /// </summary>
    /// <param name="portIndex">Zero-based inbound port index corresponding to the lane/thread ID.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public UnmanagedEgressIngestSink AcquireIngestSink(int portIndex)
    {
        ObjectDisposedException.ThrowIf(_isDisposed != 0, this);
        return host.AcquireIngestSink(portIndex);
    }

    /// <summary>
    /// Allocates an array of all available ingestion sinks pre-indexed by port.
    /// Ideal for initializing UltraGate highway bridges and multi-threaded adapter matrices.
    /// </summary>
    public UnmanagedEgressIngestSink[] AcquireAllIngestSinks()
    {
        ObjectDisposedException.ThrowIf(_isDisposed != 0, this);

        int count = host.Options.InboundPortCount;
        var sinks = new UnmanagedEgressIngestSink[count];
        for (int i = 0; i < count; i++)
        {
            sinks[i] = host.AcquireIngestSink(i);
        }
        return sinks;
    }

    #region Constructors

    /// <summary>
    /// Initializes and starts a new instance of the <see cref="EgressBootstrapper"/> class with an optional deterministic clock block.
    /// </summary>
    /// <param name="options">Configuration options governing the memory layout, ring buffers, and aggregator daemon.</param>
    /// <param name="clock">Optional unmanaged pointer to a <see cref="PlatformClockBlock"/> for deterministic simulation stepping or testing.</param>
    public EgressBootstrapper(EgressHostOptions options, PlatformClockBlock* clock = null)
        : this(CreateAndStartHost(options, clock)) { }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static EgressHost CreateAndStartHost(
        EgressHostOptions options,
        PlatformClockBlock* clock
    )
    {
        var host = new EgressHost(options, clock);
        host.Start();
        return host;
    }

    #endregion

    #region Factory Methods (Boot)

    /// <summary>
    /// Boots an active Egress service host with configured inbound SPSC ring ports,
    /// daemon sweeper thread, unmanaged driver registry, and an optional deterministic clock block.
    /// </summary>
    /// <param name="options">Configuration options governing memory layout, ring buffers, and thread priority.</param>
    /// <param name="clock">Optional unmanaged pointer to a <see cref="PlatformClockBlock"/> for deterministic simulation stepping or testing.</param>
    /// <returns>An initialized and actively sweeping <see cref="EgressBootstrapper"/> instance.</returns>
    public static EgressBootstrapper Boot(EgressHostOptions options, PlatformClockBlock* clock) =>
        new(options, clock);

    public static EgressBootstrapper Boot(EgressHostOptions options) => new(options);

    /// <summary>
    /// Boots an active Egress service host for a specific node ID with baseline defaults and an optional deterministic clock block.
    /// Automatically derives the segment name as <c>observability_telemetry_node{nodeId}</c>.
    /// </summary>
    /// <param name="nodeId">Logical cluster node identifier for this egress host instance.</param>
    /// <param name="clock">Optional unmanaged pointer to a <see cref="PlatformClockBlock"/> for deterministic simulation stepping or testing.</param>
    /// <returns>An initialized and actively sweeping <see cref="EgressBootstrapper"/> instance.</returns>
    public static EgressBootstrapper Boot(ushort nodeId, PlatformClockBlock* clock = null) =>
        Boot(EgressHostOptions.Default with { NodeId = nodeId }, clock);

    /// <summary>
    /// Boots an active Egress service host using default configuration options and an optional deterministic clock block.
    /// </summary>
    /// <param name="clock">Optional unmanaged pointer to a <see cref="PlatformClockBlock"/> for deterministic simulation stepping or testing.</param>
    /// <returns>An initialized and actively sweeping <see cref="EgressBootstrapper"/> instance.</returns>
    public static EgressBootstrapper Boot(PlatformClockBlock* clock = null) =>
        Boot(EgressHostOptions.Default, clock);

    #endregion

    /// <summary>
    /// Explicitly call the stop method of the underlying host. This is already implicitly called on Dispose.
    /// Useful for testing scenarios where the host is not managed by the host instance.
    /// </summary>
    public void Stop()
    {
        ObjectDisposedException.ThrowIf(_isDisposed != 0, this);
        host.Stop();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0)
            return;

        host.Dispose();
    }
}
