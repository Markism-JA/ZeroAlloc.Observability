using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Memory.Collections.BoundedMpsc;
using Memory.Collections.Spsc;
using Observability.Core;
using Observability.Core.Events;
using Observability.Probe.Primitives;
using Observability.Probe.Primitives.Events.Highway;
using Observability.Probe.Primitives.Events.OutOfBand;
using Observability.Probe.Primitives.Metric;
using Observability.Runtime.Probe.Daemon;
using Observability.Runtime.Probe.Gating;

namespace Observability.Runtime.Probe.Hosting;

public sealed unsafe class ProbeHost : IDisposable
{
    private const nuint _gateAlignment = 64;

    private readonly ProbeHostOptions _options;
    private readonly ushort _nodeId;
    private readonly DiagnosticGate* _gate;
    private readonly DiagnosticGateController _gateController;
    private readonly LeasedMetricSlotRegistry _metricRegistry;

    // Transport queues owned by ProbeHost
    private readonly SpscRing<EventEnvelope>[] _highwayRings;
    private readonly BoundedMpscRing<EventEnvelope> _outOfBandRing;

    // Pre-allocated managed contexts (0 allocations at call sites)
    private readonly HighwayProbeContext[] _highwayContexts;
    private readonly OutOfBandProbeContext _oobContext;

    private readonly ProbeAggregatorDaemon _aggregator;
    private int _isDisposed;

    public ushort NodeId => _options.NodeId;
    public ProbeHostOptions Options => _options;
    public DiagnosticGate* Gate => _gate;
    public DiagnosticGateController GateController => _gateController;
    public LeasedMetricSlotRegistry MetricRegistry => _metricRegistry;
    public OutOfBandProbeContext OutOfBand => _oobContext;
    public ProbeNodeContext Context => new(this);

    public ProbeHost(in ProbeSinks sinks, ProbeHostOptions options = default)
    {
        options.Validate();
        _options = options;
        _nodeId = options.NodeId;

        // Allocate highway and out-of-band lock-free ring topologies
        _highwayRings = new SpscRing<EventEnvelope>[options.HighwayCount];
        for (int i = 0; i < options.HighwayCount; i++)
        {
            _highwayRings[i] = new SpscRing<EventEnvelope>(options.RingCapacity);
        }

        // Resolve element capacity for the Bounded MPSC ring
        int oobCapacity =
            options.OutOfBandRingCapacity > 0
                ? options.OutOfBandRingCapacity
                : (
                    options.OutOfBandRingByteCapacity >= sizeof(EventEnvelope)
                        ? (int)(options.OutOfBandRingByteCapacity / sizeof(EventEnvelope))
                        : options.RingCapacity
                );

        _outOfBandRing = new BoundedMpscRing<EventEnvelope>(oobCapacity);

        // Allocate 64-byte aligned DiagnosticGate control plane
        nuint gateBytes = (nuint)sizeof(DiagnosticGate);
        _gate = (DiagnosticGate*)NativeMemory.AlignedAlloc(gateBytes, _gateAlignment);
        NativeMemory.Clear(_gate, gateBytes);

        // Pre-construct Out-Of-Band managed context wrapping its native control block
        _oobContext = new OutOfBandProbeContext(_gate, _options.NodeId, _outOfBandRing);

        // Pre-construct Highway contexts (1:1 with highway lanes)
        _highwayContexts = new HighwayProbeContext[options.HighwayCount];
        for (byte i = 0; i < options.HighwayCount; i++)
        {
            _highwayContexts[i] = new HighwayProbeContext(_gate, _nodeId, i, _highwayRings[i]);
        }

        // Construct gate controller passing the native struct directly
        _gateController = new DiagnosticGateController(
            _nodeId,
            _gate,
            _oobContext,
            sinks.GateSink,
            sinks.GateResponseSink
        );
        _gateController.SetGlobalLevel(options.InitialLevel);

        //  Initialize metric registry and bind OOB telemetry
        _metricRegistry = new LeasedMetricSlotRegistry(_options.MetricRegistryCapacity);
        _metricRegistry.BindTelemetry(in _oobContext, _options.NodeId);

        // Spin up aggregator daemon
        _aggregator = new ProbeAggregatorDaemon(
            _gate,
            sinks.EventSink,
            sinks.MetricSink,
            sinks.FlushSink,
            _highwayRings,
            _outOfBandRing,
            _metricRegistry,
            _options
        );
    }

    /// <summary>
    /// Explicitly activates the background aggregation engine.
    /// </summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_isDisposed != 0, this);
        _aggregator.Start();
    }

    /// <summary>
    /// Stops the aggregator daemon (joining its thread and running the terminal drain) without
    /// releasing rings or the metric registry. Lets owners flush telemetry through the egress
    /// transport while it is still alive, then dispose the host after dependents are gone.
    /// Idempotent.
    /// </summary>
    public void StopAggregator()
    {
        _aggregator.Dispose();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public HighwayProbeContext CreateHighwayContext(byte highwayId)
    {
        if (highwayId >= (uint)_highwayContexts.Length)
        {
            ThrowHighwayOutOfRange(highwayId, _highwayContexts.Length);
        }

        return _highwayContexts[highwayId];
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowHighwayOutOfRange(byte highwayId, int count)
    {
        throw new ArgumentOutOfRangeException(
            nameof(highwayId),
            $"HighwayId {highwayId} exceeds configured highway count ({count})."
        );
    }

    public void Dispose()
    {
        // Atomic gate prevents re-entrant or multi-caller teardown
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0)
            return;

        // Immediately close the gate so producers reject new traces
        if (_gate != null)
        {
            _gate->SetGlobalLevel(DiagnosticLevel.Off);
        }

        // Shut down daemon, join the thread within ShutdownTimeoutMs, and execute the terminal drain
        _aggregator.Dispose();

        // Safely dispose slot registry after the daemon thread has fully joined
        _metricRegistry.Dispose();

        // Reclaim unmanaged rings
        _outOfBandRing.Dispose();
        for (int i = 0; i < _highwayRings.Length; i++)
        {
            _highwayRings[i]?.Dispose();
        }

        // Free gate slab
        if (_gate != null)
        {
            NativeMemory.AlignedFree(_gate);
        }
    }
}
