using Observability.Runtime.Egress.Hosting;
using UltraGate.DataPlane.Cluster;
using UltraGate.DataPlane.Cluster.Ingress;

namespace UltraGate.Bridge.Egress;

public static class ClusterBootstrapperEgressExtensions
{
    /// <summary>
    /// Configures, wires, and binds a complete <see cref="EgressHostEnvironment"/> into the cluster
    /// during the mutable Assembly Phase.
    /// Automatically hooks <see cref="UltraGateEgressOptions.EgressServicePoolId"/> into
    /// Post-Start announcement and Pre-Stop cordoning lifecycle events.
    /// </summary>
    public static ClusterBootstrapper UseEgressHost(
        this ClusterBootstrapper bootstrapper,
        out EgressHostEnvironment environment,
        EgressHostOptions? egressOptions = null,
        UltraGateEgressOptions? transportOptions = null,
        int portIndex = 0,
        IngressBackpressurePolicy backpressurePolicy = IngressBackpressurePolicy.DropSilently,
        Action<EgressDriverBuilder>? configureDrivers = null
    )
    {
        ArgumentNullException.ThrowIfNull(bootstrapper);

        environment = EgressHostEnvironment.Create(
            host: bootstrapper.Host,
            egressOptions: egressOptions,
            transportOptions: transportOptions,
            portIndex: portIndex,
            backpressurePolicy: backpressurePolicy,
            configureDrivers: configureDrivers
        );

        return bootstrapper;
    }
}
