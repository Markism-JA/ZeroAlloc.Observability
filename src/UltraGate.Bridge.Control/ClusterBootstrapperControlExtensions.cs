using Observability.Runtime.Control.Driver;
using Observability.Runtime.Control.Router;
using Observability.Runtime.Control.Sink;
using UltraGate.DataPlane.Cluster;
using UltraGate.DataPlane.Cluster.Ingress;

namespace UltraGate.Bridge.Control;

public static class ClusterBootstrapperControlExtensions
{
    /// <summary>
    /// Configures, wires, and binds a complete <see cref="ControlHostEnvironment"/> into the cluster
    /// during the mutable Assembly Phase prior to bootstrapper sealing.
    /// </summary>
    public static ClusterBootstrapper UseControlHost(
        this ClusterBootstrapper bootstrapper,
        out ControlHostEnvironment environment,
        ControlDriverRegistry driverRegistry,
        in UnmanagedCommandSink commandSink,
        out UnmanagedAckSink ackSink,
        ControlOptions? controlOptions = null,
        UltraGateControlOptions? transportOptions = null,
        IngressBackpressurePolicy backpressurePolicy = IngressBackpressurePolicy.DropSilently
    )
    {
        ArgumentNullException.ThrowIfNull(bootstrapper);

        environment = ControlHostEnvironment.Create(
            host: bootstrapper.Host,
            driverRegistry: driverRegistry,
            commandSink: in commandSink,
            ackSink: out ackSink,
            controlOptions: controlOptions,
            transportOptions: transportOptions,
            backpressurePolicy: backpressurePolicy
        );

        return bootstrapper;
    }

    /// <summary>
    /// Convenience overload instantiating a default <see cref="ControlDriverRegistry"/>.
    /// </summary>
    public static ClusterBootstrapper UseControlHost(
        this ClusterBootstrapper bootstrapper,
        out ControlHostEnvironment environment,
        in UnmanagedCommandSink commandSink,
        out UnmanagedAckSink ackSink,
        ControlOptions? controlOptions = null,
        UltraGateControlOptions? transportOptions = null,
        IngressBackpressurePolicy backpressurePolicy = IngressBackpressurePolicy.DropSilently
    )
    {
        return bootstrapper.UseControlHost(
            environment: out environment,
            driverRegistry: new ControlDriverRegistry(),
            commandSink: in commandSink,
            ackSink: out ackSink,
            controlOptions: controlOptions,
            transportOptions: transportOptions,
            backpressurePolicy: backpressurePolicy
        );
    }
}
