using Observability.Runtime.Probe;
using Observability.Runtime.Probe.Gating;
using Observability.Runtime.Probe.Hosting;
using UltraGate.Cluster.Hosting;
using UltraGate.DataPlane.Cluster.EgressContext;
using UltraGate.DataPlane.Cluster.Hosting;
using UltraGate.DataPlane.Cluster.Ingress;
using UltraGate.DataPlane.Cluster.Ingress.Builder;

namespace UltraGate.Bridge.Probe;

/// <summary>
/// Composite lifecycle container managing unmanaged probe sinks, UltraGate egress bridge,
/// SPSC highway registry, and route registration required to run a <see cref="ProbeHost"/>.
/// Supports two-phase bootstrapping (standalone creation first, late-binding cluster transport second).
/// </summary>
public sealed class ProbeHostEnvironment : IDisposable
{
    private readonly ProbeEgressBridge _bridge;
    private readonly ProbeHost _host;
    private readonly ProbeHighwayRegistry _highways;
    private int _isDisposed;

    public ProbeHost Host => _host;
    public ProbeEgressBridge Bridge => _bridge;
    public DiagnosticGateController GateController => _host.GateController;
    public ProbeHighwayRegistry Highways => _highways;
    public ProbeNodeContext Context => new(_host);

    public ProbeHostEnvironment(
        ProbeEgressBridge bridge,
        ProbeHost host,
        ProbeHighwayRegistry highways
    )
    {
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _highways = highways ?? throw new ArgumentNullException(nameof(highways));
    }

    #region Two-Phase First-Class Bootstrapping Factory

    /// <summary>
    /// Phase 1: Bootstraps ProbeHost, unmanaged metric slots, and highway contexts FIRST.
    /// Returns a standalone environment whose OutOfBand context and MetricRegistry can be
    /// fed into ClusterHostOptions and EdgeHostOptions during the Assembly Phase.
    /// </summary>
    public static ProbeHostEnvironment CreateStandalone(
        ProbeHostOptions? probeOptions = null,
        UltraGateProbeOptions? transportOptions = null,
        Action<ProbeHighwayRegistry>? configureHighways = null
    )
    {
        ProbeHostOptions effectiveProbeOptions = probeOptions ?? ProbeHostOptions.Default;
        effectiveProbeOptions.Validate();

        UltraGateProbeOptions effectiveTransportOptions =
            transportOptions ?? UltraGateProbeOptions.Default;
        effectiveTransportOptions.Validate();

        // 1. Allocate unmanaged egress bridge (NativeOobContext starts null)
        var bridge = new ProbeEgressBridge(in effectiveTransportOptions);

        // 2. Extract C-ABI Sinks
        ProbeSinks sinks = bridge.CreateSinks();

        // 3. Instantiate Domain ProbeHost (MetricRegistry and OutOfBand are now LIVE!)
        var host = new ProbeHost(in sinks, effectiveProbeOptions);

        // 4. Connect diagnostic gate controller to bridge for remote actuation
        bridge.AttachController(host.GateController);

        // 5. Declare and materialize SPSC Highway lanes
        var highways = new ProbeHighwayRegistry();
        configureHighways?.Invoke(highways);
        highways.MaterializeAll(host);

        return new ProbeHostEnvironment(bridge, host, highways);
    }

    /// <summary>
    /// Phase 2: Late-binds an active ClusterHostEnvironment to the pre-existing ProbeHostEnvironment.
    /// Wires the out-of-band egress ring to the bridge and registers lifetime tracking.
    /// Note: Ingress routes are registered during the Assembly Phase via UseProbeHost.
    /// </summary>
    public void AttachCluster(
        ClusterHostEnvironment clusterEnv,
        IngressBackpressurePolicy backpressurePolicy = IngressBackpressurePolicy.DropSilently
    )
    {
        ArgumentNullException.ThrowIfNull(clusterEnv);
        AttachCluster(clusterEnv.Host, backpressurePolicy);
        clusterEnv.LifetimeTracker.Track(this);
    }

    /// <summary>
    /// Phase 2 overload: binds directly to ClusterHost.
    /// Late-binds the cluster OutOfBand egress context to the bridge.
    /// </summary>
    public void AttachCluster(
        ClusterHost clusterHost,
        IngressBackpressurePolicy backpressurePolicy = IngressBackpressurePolicy.DropSilently
    )
    {
        ArgumentNullException.ThrowIfNull(clusterHost);
        ThrowIfDisposed();

        // Bind the cluster OutOfBand egress context to the bridge.
        // Ingress route (0x0FB1) was already sealed into ClusterProtocolBuilder during the Assembly Phase.
        _bridge.BindClusterContext(clusterHost.AcquireOutOfBandEgressContext());
    }

    /// <summary>
    /// Binds the diagnostic gate command ingress route into the cluster protocol builder during the Assembly Phase.
    /// Automatically invoked when using clusterBuilder.UseProbeHost(probeEnv).
    /// </summary>
    public ClusterProtocolBuilder BindIngress(
        ClusterProtocolBuilder builder,
        IngressBackpressurePolicy? backpressurePolicy = null
    )
    {
        ArgumentNullException.ThrowIfNull(builder);
        ThrowIfDisposed();
        return _bridge.BindIngress(builder, backpressurePolicy);
    }

    #endregion

    #region Legacy Direct Factory Methods

    public static ProbeHostEnvironment Create(
        ClusterHost host,
        ProbeHostOptions? probeOptions = null,
        UltraGateProbeOptions? transportOptions = null,
        IngressBackpressurePolicy backpressurePolicy = IngressBackpressurePolicy.DropSilently,
        Action<ProbeHighwayRegistry>? configureHighways = null
    )
    {
        ArgumentNullException.ThrowIfNull(host);

        var highways = new ProbeHighwayRegistry();
        configureHighways?.Invoke(highways);

        return Create(
            egressContext: host.AcquireOutOfBandEgressContext(),
            ingressBuilder: host.ProtocolBuilder,
            probeOptions: probeOptions,
            transportOptions: transportOptions,
            backpressurePolicy: backpressurePolicy,
            highways: highways
        );
    }

    public static ProbeHostEnvironment Create(
        ClusterHost host,
        ProbeHighwayRegistry highwayRegistry,
        ProbeHostOptions? probeOptions = null,
        UltraGateProbeOptions? transportOptions = null,
        IngressBackpressurePolicy backpressurePolicy = IngressBackpressurePolicy.DropSilently
    )
    {
        ArgumentNullException.ThrowIfNull(host);

        return Create(
            egressContext: host.AcquireOutOfBandEgressContext(),
            ingressBuilder: host.ProtocolBuilder,
            probeOptions: probeOptions,
            transportOptions: transportOptions,
            backpressurePolicy: backpressurePolicy,
            highways: highwayRegistry
        );
    }

    public static ProbeHostEnvironment Create(
        OutOfBandEgressContext egressContext,
        ClusterProtocolBuilder ingressBuilder,
        ProbeHostOptions? probeOptions = null,
        UltraGateProbeOptions? transportOptions = null,
        IngressBackpressurePolicy backpressurePolicy = IngressBackpressurePolicy.DropSilently,
        ProbeHighwayRegistry? highways = null
    )
    {
        ArgumentNullException.ThrowIfNull(ingressBuilder);

        ProbeHostOptions effectiveProbeOptions = probeOptions ?? ProbeHostOptions.Default;
        effectiveProbeOptions.Validate();

        UltraGateProbeOptions effectiveOptions = transportOptions ?? UltraGateProbeOptions.Default;
        effectiveOptions.Validate();

        var bridge = new ProbeEgressBridge(egressContext, in effectiveOptions);
        ProbeSinks sinks = bridge.CreateSinks();
        var host = new ProbeHost(in sinks, effectiveProbeOptions);

        bridge.AttachController(host.GateController);
        bridge.BindIngress(ingressBuilder, backpressurePolicy);

        var effectiveHighways = highways ?? new ProbeHighwayRegistry();
        effectiveHighways.MaterializeAll(host);

        return new ProbeHostEnvironment(bridge, host, effectiveHighways);
    }

    #endregion

    #region Lifecycle

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _isDisposed) != 0)
        {
            throw new ObjectDisposedException(nameof(ProbeHostEnvironment));
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0)
            return;

        _host.Dispose();
        _bridge.Dispose();
    }

    #endregion
}
