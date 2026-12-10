using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Memory.Allocators;
using Memory.Collections.MirroredMpsc;
using Memory.Collections.MirroredSpsc;
using Observability.Client.Daemon;
using Observability.Client.Events;
using Observability.Client.Gating;
using Observability.Client.Metrics;
using Observability.Client.Sinks;

namespace Observability.Client.Hosting;

public sealed unsafe class ClientProbeHost : IDisposable
{
    private const int GateAlignment = 64;

    private readonly ClientProbeHostOptions _options;
    private readonly ushort _clientId;

    // Control Plane (64-byte cache-aligned native gate)
    private readonly ClientDiagnosticGate* _gate;

    // Transport rings (owned by host)
    private readonly MirroredSpscRing[] _highwayRings;
    private readonly NativeMirroredSpscRing*[] _nativeHighwayRings;
    private readonly MirroredMpscRing _outOfBandRing;

    // High-level safe contexts (pre-allocated, zero-allocation call path)
    private readonly HighwayProbeContext[] _highwayContexts;
    private readonly OutOfBandProbeContext _oobContext;

    // Subsystems
    private readonly ClientMetricRegistry _metricRegistry;
    private readonly ClientSinkRegistry _sinkRegistry;
    private readonly ClientAggregatorDaemon _daemon;

    // Pluggable sinks
    private readonly CircularWindowSink? _circularWindowSink;
    private readonly NativeFileSink? _fileSink;

    private int _isDisposed;

    #region Public Properties

    public ushort ClientId => _clientId;

    public ClientProbeHostOptions Options => _options;

    /// <summary>
    /// Gets the current global minimum logging level applied at the gate.
    /// </summary>
    public DiagnosticLevel CurrentLevel =>
        _gate != null ? _gate->CurrentLevel : DiagnosticLevel.Off;

    /// <summary>
    /// Shared Out-Of-Band logging context. Thread-safe for any concurrent producer.
    /// </summary>
    public OutOfBandProbeContext OutOfBand => _oobContext;

    /// <summary>
    /// Pre-allocated lock-free flight recorder sink (null if disabled in options).
    /// Safe for concurrent zero-copy inspection from Unity render loops and UI threads.
    /// </summary>
    public CircularWindowSink? CircularWindow => _circularWindowSink;

    /// <summary>
    /// Direct access to the metric leasing registry for creating and tracking Seqlock counters.
    /// </summary>
    public ClientMetricRegistry Metrics => _metricRegistry;

    #endregion

    public ClientProbeHost(ClientProbeHostOptions options = default)
    {
        options.Validate();
        _options = options;
        _clientId = options.ClientId;

        // Allocate and initialize 64-byte aligned Diagnostic Gate
        _gate = (ClientDiagnosticGate*)
            HeapAllocator.Allocate(ClientDiagnosticGate.Size, GateAlignment);
        if (_gate == null)
        {
            throw new OutOfMemoryException(
                "Failed to allocate native memory for ClientDiagnosticGate."
            );
        }
        _gate->Initialize(initialLevel: options.InitialLevel);

        // Allocate In-Band Mirrored SPSC Highway Lanes and bind Gate
        _highwayRings = new MirroredSpscRing[options.HighwayCount];
        _nativeHighwayRings = new NativeMirroredSpscRing*[options.HighwayCount];
        _highwayContexts = new HighwayProbeContext[options.HighwayCount];

        for (byte i = 0; i < options.HighwayCount; i++)
        {
            var ring = new MirroredSpscRing(options.HighwayRingCapacity);
            _highwayRings[i] = ring;
            _nativeHighwayRings[i] = ring.DangerousGetNativePointer();
            _highwayContexts[i] = new HighwayProbeContext(_clientId, i, ring, _gate);
        }

        // Allocate Shared Out-of-Band Mirrored MPSC Ring and bind Gate
        _outOfBandRing = new MirroredMpscRing(options.OutOfBandRingCapacity);
        _oobContext = new OutOfBandProbeContext(_clientId, _outOfBandRing, _gate);

        // Initialize Metric Slab Registry
        _metricRegistry = new ClientMetricRegistry(options.MetricRegistryCapacity);

        // Initialize Sink Registry
        _sinkRegistry = new ClientSinkRegistry(maxSinks: ClientSinkRegistry.MaxSinkCeiling);

        // Conditionally wire the Circular Window Flight Recorder
        if (options.EnableCircularWindow)
        {
            _circularWindowSink = new CircularWindowSink(options.CircularWindowCapacity);
            _circularWindowSink.RegisterWith(_sinkRegistry);
        }

        // Conditionally wire the Async Double-Buffered File Sink
        if (!string.IsNullOrEmpty(options.FileLogPath))
        {
            _fileSink = new NativeFileSink(options.FileLogPath!);
            _fileSink.RegisterWith(_sinkRegistry);
        }

        // Initialize Harvester Daemon
        _daemon = new ClientAggregatorDaemon(
            _nativeHighwayRings,
            _outOfBandRing.DangerousGetNativePointer(),
            _metricRegistry,
            _sinkRegistry,
            options
        );
    }

    #region Live Gating Control APIs

    /// <summary>
    /// Atomically updates the global minimum logging level across all highway and OOB lanes.
    /// Takes effect immediately on the next CPU clock cycle with zero memory reallocation.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetLevel(DiagnosticLevel level)
    {
        if (_isDisposed != 0)
            ThrowDisposed();
        _gate->SetLevel(level);
    }

    /// <summary>
    /// Dynamically enables or mutes an individual logical diagnostic channel (0..63) via atomic bitmask.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetChannelEnabled(uint channelId, bool enabled)
    {
        if (_isDisposed != 0)
            ThrowDisposed();
        _gate->SetChannelEnabled(channelId, enabled);
    }

    #endregion

    #region Control & Execution

    /// <summary>
    /// Starts the background aggregator daemon thread and spins up registered active sinks.
    /// </summary>
    public void Start()
    {
        if (_isDisposed != 0)
            ThrowDisposed();

        _daemon.Start();
    }

    /// <summary>
    /// Executes a single synchronous drain sweep across all highway lanes and the out-of-band ring.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int SweepOnce(int maxBatchFrames = 64)
    {
        if (_isDisposed != 0)
            ThrowDisposed();

        return _daemon.SweepOnce(maxBatchFrames);
    }

    /// <summary>
    /// Resolves the dedicated Single-Producer Single-Consumer (SPSC) highway logging context for a given lane.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public HighwayProbeContext GetHighwayContext(byte highwayId)
    {
        if (highwayId >= (uint)_highwayContexts.Length)
        {
            ThrowHighwayOutOfRange(highwayId, _highwayContexts.Length);
        }

        return _highwayContexts[highwayId];
    }

    #endregion

    #region Safe Lifecycle & Teardown

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0)
            return;

        // Immediately shut the gate to Off so producer threads reject new logs
        if (_gate != null)
        {
            _gate->SetLevel(DiagnosticLevel.Off);
        }

        // Terminate daemon and join the worker thread (executes final terminal drain sweep)
        _daemon.Dispose();

        // Tear down active driver sinks
        _fileSink?.Dispose();
        _circularWindowSink?.Dispose();
        _sinkRegistry.Dispose();

        // Reclaim metrics slab
        _metricRegistry.Dispose();

        // Free unmanaged virtual memory ring buffers
        _outOfBandRing.Dispose();
        for (int i = 0; i < _highwayRings.Length; i++)
        {
            _highwayRings[i].Dispose();
        }

        // Free unmanaged gate slab after all readers have stopped
        if (_gate != null)
        {
            HeapAllocator.Free(_gate);
        }
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowHighwayOutOfRange(byte highwayId, int count) =>
        throw new ArgumentOutOfRangeException(
            nameof(highwayId),
            $"HighwayId {highwayId} exceeds configured highway count ({count})."
        );

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowDisposed() =>
        throw new ObjectDisposedException(nameof(ClientProbeHost));

    #endregion
}
