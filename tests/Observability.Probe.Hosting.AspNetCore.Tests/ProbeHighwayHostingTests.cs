using Microsoft.Extensions.DependencyInjection;
using Observability.Core;
using Observability.Probe.Hosting.AspNetCore.Extensions;
using Observability.Probe.Primitives.Events.Highway;
using Observability.Runtime.Probe.Hosting;
using UltraGate.Bridge.Probe;
using UltraGate.Cluster.Hosting.AspNetCore.Extensions;
using UltraGate.DataPlane.Cluster.Drivers.InProcess;

namespace Observability.Probe.Hosting.AspNetCore.Tests;

public class ProbeHighwayHostingTests
{
    [Fact]
    public void ProbeHighwayRegistry_NamedHighways_ResolvedViaRegistryAndKeyedServices()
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
            probe.ConfigureProbe(opts => opts with
            {
                NodeId = 10,
                HighwayCount = 4,
                InitialLevel = DiagnosticLevel.Info,
            });

            probe.DefineHighway("Simulation");
            probe.DefineHighway("Networking");
            probe.DefineHighway("Physics", highwayId: 3);
        });

        using var provider = services.BuildServiceProvider();

        var registry = provider.GetRequiredService<ProbeHighwayRegistry>();
        Assert.NotNull(registry);
        Assert.Equal(3, registry.Count);

        var simHighway = registry.GetHighway("Simulation");
        var netHighway = registry.GetHighway("Networking");
        var physHighway = registry.GetHighway("Physics");

        Assert.NotNull(simHighway);
        Assert.NotNull(netHighway);
        Assert.NotNull(physHighway);

        Assert.Equal(0, simHighway.HighwayId);
        Assert.Equal(1, netHighway.HighwayId);
        Assert.Equal(3, physHighway.HighwayId);

        // Verify Keyed DI Resolution
        var keyedSim = provider.GetRequiredKeyedService<HighwayProbeContext>("Simulation");
        var keyedNet = provider.GetRequiredKeyedService<HighwayProbeContext>("Networking");
        var keyedPhys = provider.GetRequiredKeyedService<HighwayProbeContext>("Physics");
        var keyedPhysById = provider.GetRequiredKeyedService<HighwayProbeContext>((object)(byte)3);

        Assert.Same(simHighway, keyedSim);
        Assert.Same(netHighway, keyedNet);
        Assert.Same(physHighway, keyedPhys);
        Assert.Same(physHighway, keyedPhysById);
    }

    [Fact]
    public void ProbeHighwayRegistry_DuplicateName_ThrowsInvalidOperationException()
    {
        var registry = new ProbeHighwayRegistry();
        registry.DefineHighway("SimLane");

        Assert.Throws<InvalidOperationException>(() =>
        {
            registry.DefineHighway("SimLane");
        });
    }

    [Fact]
    public void ProbeHighwayRegistry_DuplicateExplicitId_ThrowsInvalidOperationException()
    {
        var registry = new ProbeHighwayRegistry();
        registry.DefineHighway("LaneA", highwayId: 2);

        Assert.Throws<InvalidOperationException>(() =>
        {
            registry.DefineHighway("LaneB", highwayId: 2);
        });
    }

    [Fact]
    public void ProbeHighwayRegistry_ExceedsHighwayCount_ThrowsOnMaterialize()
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
            probe.ConfigureProbe(opts => opts with
            {
                NodeId = 11,
                HighwayCount = 2,
            });

            probe.DefineHighway("Lane1");
            probe.DefineHighway("Lane2");
            probe.DefineHighway("Lane3"); // Exceeds HighwayCount of 2
        });

        using var provider = services.BuildServiceProvider();
        Assert.Throws<InvalidOperationException>(() =>
        {
            provider.GetRequiredService<ProbeHostEnvironment>();
        });
    }
}
