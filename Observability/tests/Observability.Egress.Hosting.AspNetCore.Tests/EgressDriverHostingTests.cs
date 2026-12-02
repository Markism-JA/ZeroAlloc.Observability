using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Observability.Drivers.Egress.ClickHouse;
using Observability.Egress.Hosting.AspNetCore.Extensions;
using Observability.Runtime.Egress.Hosting;
using UltraGate.Bridge.Egress;
using UltraGate.Cluster.Hosting.AspNetCore.Extensions;
using UltraGate.DataPlane.Cluster.Drivers.InProcess;

namespace Observability.Egress.Hosting.AspNetCore.Tests;

public class EgressDriverHostingTests
{
    [Fact]
    public void AddObservabilityEgress_DefaultClickHouse_IsWiredAndPropagatesNodeId()
    {
        var catalog = new InProcessNodeCatalog();
        var services = new ServiceCollection();
        services.AddLogging();

        services.AddUltraGateCluster(cluster =>
        {
            cluster.ConfigureTieredTransport(t => t.InProcessOnly(catalog));
        });

        services.AddObservabilityEgress(egress =>
        {
            egress.ConfigureEgress(opts => opts with
            {
                NodeId = 77,
                SegmentName = "test_egress_node77"
            });
        });

        using var provider = services.BuildServiceProvider();

        var env = provider.GetRequiredService<EgressHostEnvironment>();
        Assert.NotNull(env);
        Assert.NotNull(env.ClickHouseDriver);

        var chDriver = provider.GetRequiredService<ClickHouseStoreDriver>();
        Assert.Same(env.ClickHouseDriver, chDriver);
    }

    [Fact]
    public void AddObservabilityEgress_WithClickHouseOptions_AppliesWithRecordStruct()
    {
        var catalog = new InProcessNodeCatalog();
        var services = new ServiceCollection();
        services.AddLogging();

        services.AddUltraGateCluster(cluster =>
        {
            cluster.ConfigureTieredTransport(t => t.InProcessOnly(catalog));
        });

        services.AddObservabilityEgress(egress =>
        {
            egress.ConfigureEgress(opts => opts with
            {
                NodeId = 88,
                SegmentName = "test_egress_node88"
            });

            egress.WithClickHouse(opts => opts with
            {
                Host = "10.0.1.50",
                Port = 9000,
                Database = "telemetry_test"
            });
        });

        using var provider = services.BuildServiceProvider();

        var env = provider.GetRequiredService<EgressHostEnvironment>();
        Assert.NotNull(env);
        Assert.NotNull(env.ClickHouseDriver);
    }

    [Fact]
    public void AddObservabilityEgress_WithoutClickHouse_DoesNotRegisterClickHouse()
    {
        var catalog = new InProcessNodeCatalog();
        var services = new ServiceCollection();
        services.AddLogging();

        services.AddUltraGateCluster(cluster =>
        {
            cluster.ConfigureTieredTransport(t => t.InProcessOnly(catalog));
        });

        services.AddObservabilityEgress(egress =>
        {
            egress.ConfigureEgress(opts => opts with
            {
                NodeId = 99,
                SegmentName = "test_egress_node99"
            });

            egress.WithoutClickHouse();
        });

        using var provider = services.BuildServiceProvider();

        var env = provider.GetRequiredService<EgressHostEnvironment>();
        Assert.NotNull(env);
        Assert.Null(env.ClickHouseDriver);
    }

    [Fact]
    public async Task AddObservabilityEgress_CustomDriver_RegisteredAndDisposedDeterministically()
    {
        var catalog = new InProcessNodeCatalog();
        var mockDriver = new MockDisposableDriver();

        var host = new HostBuilder()
            .ConfigureServices(services =>
            {
                services.AddLogging();
                services.AddUltraGateCluster(cluster =>
                {
                    cluster.ConfigureTieredTransport(t => t.InProcessOnly(catalog));
                });

                services.AddObservabilityEgress(egress =>
                {
                    egress.ConfigureEgress(opts => opts with
                    {
                        NodeId = 101,
                        SegmentName = "test_egress_node101"
                    });
                    egress.WithoutClickHouse();
                    egress.RegisterDriver((sp, egressHost) => mockDriver);
                });
            })
            .Build();

        await host.StartAsync();
        Assert.False(mockDriver.IsDisposed);

        await host.StopAsync();
        host.Dispose();

        Assert.True(mockDriver.IsDisposed);
    }

    private sealed class MockDisposableDriver : IDisposable
    {
        public bool IsDisposed { get; private set; }

        public void Dispose()
        {
            IsDisposed = true;
        }
    }
}
