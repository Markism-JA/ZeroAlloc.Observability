using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Observability.Core;
using Observability.Probe.Hosting.AspNetCore.Extensions;
using Observability.Runtime.Probe.Gating;
using Observability.Runtime.Probe.Hosting;
using UltraGate.Cluster.Hosting.AspNetCore.Extensions;
using UltraGate.DataPlane.Cluster.Drivers.InProcess;

namespace Observability.Probe.Hosting.AspNetCore.Tests;

public class ProbeHostingLifecycleTests
{
    [Fact]
    public async Task HostedService_StartsProbeHost_And_ShutsDownDeterministically()
    {
        var catalog = new InProcessNodeCatalog();

        var host = new HostBuilder()
            .ConfigureServices(services =>
            {
                services.AddLogging();
                services.AddUltraGateCluster(cluster =>
                {
                    cluster.ConfigureHost(opts => opts with { NodeId = 1, QuiesceSleepTimeoutMs = 1 });
                    cluster.ConfigureTieredTransport(t => t.InProcessOnly(catalog));
                });

                services.AddObservabilityProbe(probe =>
                {
                    probe.ConfigureProbe(opts => opts with
                    {
                        NodeId = 1,
                        HighwayCount = 1,
                        InitialLevel = DiagnosticLevel.Info,
                    });
                });
            })
            .Build();

        await host.StartAsync();

        var probeHost = host.Services.GetRequiredService<ProbeHost>();
        var gateController = probeHost.GateController;

        unsafe
        {
            Assert.Equal((byte)DiagnosticLevel.Info, probeHost.Gate->GlobalLevel);
        }

        await host.StopAsync();

        unsafe
        {
            Assert.Equal((byte)DiagnosticLevel.Off, probeHost.Gate->GlobalLevel);
        }

        host.Dispose();
    }

    [Fact]
    public void UltraGateBuilder_AddObservabilityProbe_WiresCorrectly()
    {
        var catalog = new InProcessNodeCatalog();
        var services = new ServiceCollection();
        services.AddLogging();

        services.AddUltraGateCluster(cluster =>
        {
            cluster.ConfigureHost(opts => opts with { NodeId = 10 });
            cluster.ConfigureTieredTransport(t => t.InProcessOnly(catalog));
            cluster.AddObservabilityProbe(probe =>
            {
                probe.ConfigureProbe(opts => opts with { NodeId = 10 });
            });
        });

        using var provider = services.BuildServiceProvider();
        var probeHost = provider.GetRequiredService<ProbeHost>();

        Assert.Equal(10, probeHost.NodeId);
    }
}
