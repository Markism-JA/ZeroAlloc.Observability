using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Observability.Core;
using UltraGate.Bridge.Probe;
using UltraGate.Cluster.Hosting;
using UltraGate.DataPlane.Cluster.Hosting;
using UltraGate.DataPlane.Cluster.Ingress;

namespace Observability.Probe.Hosting.AspNetCore.Lifecycle;

internal sealed class ObservabilityProbeHostedService(
    ProbeHostEnvironment environment,
    ClusterHostEnvironment? clusterEnvironment = null,
    ClusterHost? clusterHost = null,
    IngressBackpressurePolicy backpressurePolicy = IngressBackpressurePolicy.DropSilently,
    ILogger<ObservabilityProbeHostedService>? logger = null
) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Phase 2 Late-Binding: Attach Cluster if present in DI container
        if (clusterEnvironment != null)
        {
            logger?.LogInformation(
                "[Observability Probe DI] Late-binding ClusterHostEnvironment to ProbeEgressBridge..."
            );
            environment.AttachCluster(clusterEnvironment, backpressurePolicy);
        }
        else if (clusterHost != null)
        {
            logger?.LogInformation(
                "[Observability Probe DI] Late-binding ClusterHost to ProbeEgressBridge..."
            );
            environment.AttachCluster(clusterHost, backpressurePolicy);
        }

        // Activate Background Aggregator Daemon
        logger?.LogInformation(
            "[Observability Probe DI] Activating ProbeHost Daemon (NodeId: {NodeId}, Highways: {Highways})...",
            environment.Host.NodeId,
            environment.Highways.Count
        );

        environment.Host.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        logger?.LogInformation(
            "[Observability Probe DI] Halting ProbeHost (NodeId: {NodeId})...",
            environment.Host.NodeId
        );

        // Turn gate off immediately to reject new traces during application drain
        environment.GateController.SetGlobalLevel(DiagnosticLevel.Off);

        return Task.CompletedTask;
    }
}
