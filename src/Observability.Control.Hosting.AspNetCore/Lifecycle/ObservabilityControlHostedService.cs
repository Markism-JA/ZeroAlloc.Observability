using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using UltraGate.Bridge.Control;
using UltraGate.DataPlane.Cluster.Hosting;

namespace Observability.Control.Hosting.AspNetCore.Lifecycle;

public sealed class ObservabilityControlHostedService(
    ControlHostEnvironment? hostEnv,
    UltraGateControlChannel? clientChannel,
    ClusterHost? clusterHost,
    IDisposable? lifetimeHolder,
    ILogger<ObservabilityControlHostedService>? logger = null
) : IHostedService, IDisposable
{
    private int _isDisposed;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        logger?.LogInformation("[Control DI] Starting Observability Control hosted service...");

        if (clusterHost != null)
        {
            var egress = clusterHost.AcquireOutOfBandEgressContext();
            hostEnv?.AttachEgress(in egress);
            clientChannel?.AttachEgress(in egress);
        }

        if (clientChannel != null)
        {
            logger?.LogDebug("[Control DI] Arming UltraGate control channel...");
            await clientChannel.ConnectAsync(cancellationToken).ConfigureAwait(false);
        }

        if (hostEnv != null)
        {
            logger?.LogDebug("[Control DI] Starting ControlRouter transport drivers...");
            hostEnv.Router.Start();
        }

        logger?.LogInformation("[Control DI] Observability Control hosted service is active.");
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        logger?.LogInformation("[Control DI] Stopping Observability Control hosted service...");
        Dispose();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0)
            return;

        try
        {
            hostEnv?.Dispose();
        }
        catch (Exception ex)
        {
            logger?.LogWarning(
                ex,
                "[Control DI] Exception during ControlHostEnvironment disposal."
            );
        }

        try
        {
            clientChannel?.Dispose();
        }
        catch (Exception ex)
        {
            logger?.LogWarning(
                ex,
                "[Control DI] Exception during UltraGateControlChannel disposal."
            );
        }

        try
        {
            lifetimeHolder?.Dispose();
        }
        catch (Exception ex)
        {
            logger?.LogWarning(
                ex,
                "[Control DI] Exception during CommandHandler lifetime disposal."
            );
        }
    }
}
