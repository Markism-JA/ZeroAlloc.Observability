using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using UltraGate.Bridge.Egress;

namespace Observability.Egress.Hosting.AspNetCore.Lifecycle;

internal sealed class ObservabilityEgressHostedService(
    EgressHostEnvironment environment,
    ILogger<ObservabilityEgressHostedService>? logger = null
) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        logger?.LogInformation(
            "[Observability Egress DI] Activating EgressHost (NodeId: {NodeId}, InboundPorts: {Ports})...",
            environment.Host.NodeId,
            environment.Host.Options.InboundPortCount
        );

        environment.Host.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        logger?.LogInformation(
            "[Observability Egress DI] Halting EgressHost (NodeId: {NodeId})...",
            environment.Host.NodeId
        );

        environment.Host.Stop();
        return Task.CompletedTask;
    }
}
