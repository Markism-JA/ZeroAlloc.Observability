using System.Runtime.CompilerServices;
using Observability.Runtime.Control.Driver;
using Observability.Runtime.Control.Router;
using Observability.Runtime.Control.Sink;
using UltraGate.DataPlane.Cluster.EgressContext;
using UltraGate.DataPlane.Cluster.Hosting;
using UltraGate.DataPlane.Cluster.Ingress;
using UltraGate.DataPlane.Cluster.Ingress.Builder;

namespace UltraGate.Bridge.Control;

public sealed class ControlHostEnvironment : IDisposable
{
    private readonly ControlRouter _router;
    private readonly UltraGateControlBridge _bridge;
    private readonly UnmanagedAckSink _ackSink;
    private int _isDisposed;

    public ControlRouter Router => _router;
    public UltraGateControlBridge Bridge => _bridge;
    public ref readonly UnmanagedAckSink AckSink => ref _ackSink;

    public ControlHostEnvironment(
        ControlDriverRegistry driverRegistry,
        in UnmanagedCommandSink commandSink,
        in OutOfBandEgressContext egressContext = default,
        ControlOptions? controlOptions = null,
        UltraGateControlOptions? transportOptions = null
    )
    {
        ArgumentNullException.ThrowIfNull(driverRegistry);

        ControlOptions effectiveControlOptions = controlOptions ?? ControlOptions.Default;
        effectiveControlOptions.Validate();

        UltraGateControlOptions effectiveOptions =
            transportOptions ?? UltraGateControlOptions.Default;
        effectiveOptions.Validate();

        _router = new ControlRouter(driverRegistry, effectiveControlOptions);
        _ackSink = _router.AcquireAckSink();
        _router.BindCommandSink(commandSink);

        _bridge = new UltraGateControlBridge(_router, in egressContext, in effectiveOptions);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AttachEgress(in OutOfBandEgressContext egressContext)
    {
        _bridge.AttachEgress(in egressContext);
    }

    public static ControlHostEnvironment Create(
        ClusterHost host,
        ControlDriverRegistry driverRegistry,
        in UnmanagedCommandSink commandSink,
        out UnmanagedAckSink ackSink,
        ControlOptions? controlOptions = null,
        UltraGateControlOptions? transportOptions = null,
        IngressBackpressurePolicy backpressurePolicy = IngressBackpressurePolicy.DropSilently
    )
    {
        ArgumentNullException.ThrowIfNull(host);

        var egressContext = host.AcquireOutOfBandEgressContext();
        return Create(
            egressContext: in egressContext,
            ingressBuilder: host.ProtocolBuilder,
            driverRegistry: driverRegistry,
            commandSink: in commandSink,
            ackSink: out ackSink,
            controlOptions: controlOptions,
            transportOptions: transportOptions,
            backpressurePolicy: backpressurePolicy
        );
    }

    public static ControlHostEnvironment Create(
        in OutOfBandEgressContext egressContext,
        ClusterProtocolBuilder ingressBuilder,
        ControlDriverRegistry driverRegistry,
        in UnmanagedCommandSink commandSink,
        out UnmanagedAckSink ackSink,
        ControlOptions? controlOptions = null,
        UltraGateControlOptions? transportOptions = null,
        IngressBackpressurePolicy backpressurePolicy = IngressBackpressurePolicy.DropSilently
    )
    {
        ArgumentNullException.ThrowIfNull(ingressBuilder);
        ArgumentNullException.ThrowIfNull(driverRegistry);

        var environment = new ControlHostEnvironment(
            driverRegistry: driverRegistry,
            commandSink: in commandSink,
            egressContext: in egressContext,
            controlOptions: controlOptions,
            transportOptions: transportOptions
        );

        ackSink = environment.AckSink;
        environment.BindIngress(ingressBuilder, backpressurePolicy);

        return environment;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void BindIngress(
        ClusterProtocolBuilder ingressBuilder,
        IngressBackpressurePolicy backpressurePolicy = IngressBackpressurePolicy.DropSilently
    )
    {
        ArgumentNullException.ThrowIfNull(ingressBuilder);
        ThrowIfDisposed();

        _bridge.BindIngress(ingressBuilder, backpressurePolicy);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _isDisposed) != 0)
        {
            throw new ObjectDisposedException(nameof(ControlHostEnvironment));
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0)
            return;

        _bridge.Dispose();
        _router.Dispose();
    }
}
