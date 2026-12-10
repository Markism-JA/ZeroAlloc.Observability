using Microsoft.Extensions.DependencyInjection;
using Observability.Core;
using Observability.Probe.Hosting.AspNetCore.Extensions;
using Observability.Probe.Primitives.Events.OutOfBand;
using Observability.Runtime.Probe.Hosting;
using UltraGate.Bridge.Probe;
using UltraGate.Cluster.Hosting.AspNetCore.Extensions;
using UltraGate.DataPlane.Cluster.Drivers.InProcess;
using UltraGate.DataPlane.Cluster.Hosting;
using UltraGate.DataPlane.Cluster.Ingress;

namespace Observability.Probe.Hosting.AspNetCore.Tests;

public class ProbeHostingAssemblyTests
{
    [Fact]
    public void BuilderOptions_AreConfiguredProperly()
    {
        var catalog = new InProcessNodeCatalog();
        var services = new ServiceCollection();
        services.AddLogging();

        services.AddUltraGateCluster(cluster =>
        {
            cluster.ConfigureTieredTransport(t => t.InProcessOnly(catalog));
        });

        services.AddObservabilityProbe(probe =>
        {
            probe.ConfigureProbe(opts =>
                opts with
                {
                    NodeId = 42,
                    HighwayCount = 2,
                    RingCapacity = 256,
                    InitialLevel = DiagnosticLevel.Info,
                }
            );
            probe.ConfigureTransport(opts =>
                opts with
                {
                    TelemetryBatchProtocolId = 0x0500,
                    GateCommandProtocolId = 0x0501,
                    GateAckProtocolId = 0x0502,
                    EgressServicePoolId = 0x50,
                }
            );
            probe.WithBackpressurePolicy(IngressBackpressurePolicy.DropAndAudit);
        });

        using var provider = services.BuildServiceProvider();
        var host = provider.GetRequiredService<ProbeHost>();
        var bridge = provider.GetRequiredService<ProbeEgressBridge>();
        var oob = provider.GetRequiredService<OutOfBandProbeContext>();
        var controller = host.GateController;

        Assert.Equal(42, host.NodeId);
        Assert.Equal(2, host.Options.HighwayCount);
        Assert.Equal(DiagnosticLevel.Info, host.Options.InitialLevel);
        Assert.Equal(0x0500, bridge.Options.TelemetryBatchProtocolId);
        Assert.Equal(0x0501, bridge.Options.GateCommandProtocolId);
        Assert.Equal(0x0502, bridge.Options.GateAckProtocolId);
        Assert.Equal(0x50, bridge.Options.EgressServicePoolId);
        Assert.Equal(42, controller.NodeId);
        Assert.Equal(42, oob.NodeId);
    }

    [Fact]
    public void CustomEnvironmentFactory_OverridesDefaultResolution()
    {
        var services = new ServiceCollection();
        services.AddLogging();

        var clusterHost = new ClusterHost(new ClusterHostOptions { NodeId = 99 });
        var customEnv = ProbeHostEnvironment.Create(
            clusterHost,
            probeOptions: new ProbeHostOptions { NodeId = 99 }
        );

        services.AddObservabilityProbe(probe =>
        {
            probe.UseCustomEnvironment(_ => customEnv);
        });

        using var provider = services.BuildServiceProvider();
        var resolvedEnv = provider.GetRequiredService<ProbeHostEnvironment>();
        var host = provider.GetRequiredService<ProbeHost>();

        Assert.Same(customEnv, resolvedEnv);
        Assert.Equal(99, host.NodeId);
    }
}
