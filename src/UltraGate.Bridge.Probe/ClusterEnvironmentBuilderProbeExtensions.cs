using UltraGate.Cluster.Hosting.Builder;
using UltraGate.DataPlane.Cluster.Hosting;
using UltraGate.DataPlane.Cluster.Ingress;

namespace UltraGate.Bridge.Probe;

public static class ClusterEnvironmentBuilderProbeExtensions
{
    /// <summary>
    /// Attaches a pre-bootstrapped ProbeHostEnvironment to the ClusterEnvironmentBuilder.
    /// Automatically injects the ProbeHost's live MetricRegistry and OutOfBand context into ClusterHostOptions
    /// and registers the diagnostic gate ingress route during the Assembly Phase.
    /// </summary>
    public static ClusterEnvironmentBuilder UseProbeHost(
        this ClusterEnvironmentBuilder clusterBuilder,
        ProbeHostEnvironment probeEnv,
        IngressBackpressurePolicy backpressurePolicy = IngressBackpressurePolicy.DropSilently
    )
    {
        ArgumentNullException.ThrowIfNull(clusterBuilder);
        ArgumentNullException.ThrowIfNull(probeEnv);

        // Inject live telemetry into ClusterHostOptions during the Assembly Phase
        clusterBuilder.ConfigureHost(opts =>
            opts with
            {
                Telemetry = new ClusterTelemetryOptions
                {
                    ProbeContext = probeEnv.Context.OutOfBand,
                    MetricRegistry = probeEnv.Host.MetricRegistry,
                    EnableAggregatorMetrics = true,
                    EnableWorkerMetrics = true,
                    EnableTransportRegistryMetrics = true,
                },
            }
        );

        // Register a diagnostic gate ingress route during the Assembly Phase
        clusterBuilder.ConfigureRoutes(
            (protocolBuilder, _) =>
            {
                probeEnv.Bridge.BindIngress(protocolBuilder, backpressurePolicy);
            }
        );

        return clusterBuilder;
    }
}
