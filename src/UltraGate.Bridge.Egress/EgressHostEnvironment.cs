using Observability.Drivers.Egress.ClickHouse;
using Observability.Runtime.Egress.Drivers;
using Observability.Runtime.Egress.Hosting;
using UltraGate.DataPlane.Cluster.Hosting;
using UltraGate.DataPlane.Cluster.Ingress;
using UltraGate.DataPlane.Cluster.Ingress.Builder;

namespace UltraGate.Bridge.Egress;

/// <summary>
/// Composite lifecycle container managing unmanaged Egress storage drivers, UltraGate ingress bridge,
/// driver lifetime tracking, and cluster Anycast service pool subscription hooks required to run an <see cref="EgressHost"/>.
/// </summary>
public sealed unsafe class EgressHostEnvironment : IDisposable
{
    private readonly EgressIngressBridge _bridge;
    private readonly EgressHost _host;
    private readonly EgressDriverLifetimeTracker _lifetimeTracker;
    private readonly ClickHouseStoreDriver? _clickHouseDriver;
    private int _isDisposed;

    public EgressHost Host => _host;
    public EgressIngressBridge Bridge => _bridge;
    public EgressDriverRegistry Registry => _host.Registry;
    public ClickHouseStoreDriver? ClickHouseDriver => _clickHouseDriver;
    public EgressDriverLifetimeTracker LifetimeTracker => _lifetimeTracker;

    private EgressHostEnvironment(
        EgressIngressBridge bridge,
        EgressHost host,
        EgressDriverLifetimeTracker lifetimeTracker,
        ClickHouseStoreDriver? clickHouseDriver
    )
    {
        _bridge = bridge;
        _host = host;
        _lifetimeTracker = lifetimeTracker;
        _clickHouseDriver = clickHouseDriver;
    }

    #region Factory Methods

    /// <summary>
    /// Preferred overload: wires EgressHost to ClusterHost and auto-registers TelemetryEgressServicePool Anycast routing via lifecycle hooks.
    /// </summary>
    public static EgressHostEnvironment Create(
        ClusterHost host,
        EgressHostOptions? egressOptions = null,
        UltraGateEgressOptions? transportOptions = null,
        int portIndex = 0,
        IngressBackpressurePolicy backpressurePolicy = IngressBackpressurePolicy.DropSilently,
        Action<EgressDriverBuilder>? configureDrivers = null
    )
    {
        ArgumentNullException.ThrowIfNull(host);

        var driverBuilder = new EgressDriverBuilder();
        configureDrivers?.Invoke(driverBuilder);

        return Create(
            host: host,
            driverBuilder: driverBuilder,
            egressOptions: egressOptions,
            transportOptions: transportOptions,
            portIndex: portIndex,
            backpressurePolicy: backpressurePolicy
        );
    }

    public static EgressHostEnvironment Create(
        ClusterHost host,
        EgressDriverBuilder driverBuilder,
        EgressHostOptions? egressOptions = null,
        UltraGateEgressOptions? transportOptions = null,
        int portIndex = 0,
        IngressBackpressurePolicy backpressurePolicy = IngressBackpressurePolicy.DropSilently
    )
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(driverBuilder);

        UltraGateEgressOptions effectiveOptions =
            transportOptions ?? UltraGateEgressOptions.Default;

        // Post-Start: Once drivers and daemons are live, announce Anycast telemetry egress availability
        host.RegisterPostStartHook(context =>
        {
            context.SubscribeGroup(effectiveOptions.EgressServicePoolId);
            context.SubscribeGroup(effectiveOptions.EgressListenerGroup);
        });

        // Pre-Stop: Cordon egress node immediately before stopping drivers and daemons
        host.RegisterPreStopHook(context =>
        {
            context.UnsubscribeGroup(effectiveOptions.EgressServicePoolId);
            context.UnsubscribeGroup(effectiveOptions.EgressListenerGroup);
        });

        return Create(
            ingressBuilder: host.ProtocolBuilder,
            driverBuilder: driverBuilder,
            egressOptions: egressOptions,
            transportOptions: effectiveOptions,
            portIndex: portIndex,
            backpressurePolicy: backpressurePolicy
        );
    }

    /// <summary>
    /// Primitive overload: for decoupled wiring, headless testing, or bespoke pipelines.
    /// </summary>
    public static EgressHostEnvironment Create(
        ClusterProtocolBuilder ingressBuilder,
        EgressHostOptions? egressOptions = null,
        UltraGateEgressOptions? transportOptions = null,
        int portIndex = 0,
        IngressBackpressurePolicy backpressurePolicy = IngressBackpressurePolicy.DropSilently,
        Action<EgressDriverBuilder>? configureDrivers = null
    )
    {
        var driverBuilder = new EgressDriverBuilder();
        configureDrivers?.Invoke(driverBuilder);

        return Create(
            ingressBuilder: ingressBuilder,
            driverBuilder: driverBuilder,
            egressOptions: egressOptions,
            transportOptions: transportOptions,
            portIndex: portIndex,
            backpressurePolicy: backpressurePolicy
        );
    }

    public static EgressHostEnvironment Create(
        ClusterProtocolBuilder ingressBuilder,
        EgressDriverBuilder driverBuilder,
        EgressHostOptions? egressOptions = null,
        UltraGateEgressOptions? transportOptions = null,
        int portIndex = 0,
        IngressBackpressurePolicy backpressurePolicy = IngressBackpressurePolicy.DropSilently
    )
    {
        ArgumentNullException.ThrowIfNull(ingressBuilder);
        ArgumentNullException.ThrowIfNull(driverBuilder);

        EgressHostOptions effectiveEgressOptions = egressOptions ?? EgressHostOptions.Default;
        effectiveEgressOptions.Validate();

        UltraGateEgressOptions effectiveOptions =
            transportOptions ?? UltraGateEgressOptions.Default;
        effectiveOptions.Validate();

        // 1. Instantiate Domain EgressHost
        var host = new EgressHost(effectiveEgressOptions);

        // 2. Acquire unmanaged ingest sink
        var sink = host.AcquireIngestSink(portIndex);

        // 3. Allocate ingress bridge with pre-allocated staging memory
        var bridge = new EgressIngressBridge(sink, in effectiveOptions);

        // 4. Register data plane routes onto UltraGate
        bridge.BindIngress(ingressBuilder, backpressurePolicy);

        // 5. Materialize and register configured egress storage drivers
        var lifetimeTracker = new EgressDriverLifetimeTracker();
        var clickHouseDriver = driverBuilder.ApplyDrivers(host, host.Registry, lifetimeTracker);

        return new EgressHostEnvironment(bridge, host, lifetimeTracker, clickHouseDriver);
    }

    #endregion

    #region Lifecycle

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0)
            return;

        // Reverse dependency teardown
        _host.Dispose();
        _bridge.Dispose();
        _lifetimeTracker.Dispose();
    }

    #endregion
}
