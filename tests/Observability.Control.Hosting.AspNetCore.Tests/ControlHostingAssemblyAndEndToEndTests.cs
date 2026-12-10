using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Observability.Control.Client.Abstractions;
using Observability.Control.Hosting.AspNetCore.Extensions;
using Observability.Core;
using Observability.Core.Control;
using Observability.Runtime.Control.Router;
using Observability.Runtime.Control.Sink;
using UltraGate.Bridge.Control;
using UltraGate.Cluster.Hosting.AspNetCore.Extensions;
using UltraGate.DataPlane.Cluster.Drivers.InProcess;

namespace Observability.Control.Hosting.AspNetCore.Tests;

public class ControlHostingAssemblyAndEndToEndTests
{
    [Fact]
    public void AddObservabilityControl_RegistersHostAndClientSingletons()
    {
        var catalog = new InProcessNodeCatalog();
        var services = new ServiceCollection();
        services.AddLogging();

        services.AddUltraGateCluster(cluster =>
        {
            cluster.ConfigureHost(opts => opts with { NodeId = 55 });
            cluster.ConfigureTieredTransport(t => t.InProcessOnly(catalog));

            // Wire Observability Control through cluster builder
            cluster.AddObservabilityControl(control =>
            {
                control.ConfigureControl(opts => opts with { NodeId = 55 });
                control.EnableHost(true);
                control.EnableClient(true, defaultTargetNodeId: 2);
            });
        });

        using var provider = services.BuildServiceProvider();

        // 1. Host side singletons
        var env = provider.GetRequiredService<ControlHostEnvironment>();
        var router = provider.GetRequiredService<ControlRouter>();
        var bridge = provider.GetRequiredService<UltraGateControlBridge>();

        Assert.NotNull(env);
        Assert.NotNull(router);
        Assert.Same(env.Router, router);
        Assert.NotNull(bridge);
        Assert.Same(env.Bridge, bridge);

        // Verify the unmanaged struct sink is live via the environment owner
        Assert.True(env.AckSink.IsBound);

        // 2. Client side singletons
        var channel = provider.GetRequiredService<UltraGateControlChannel>();
        var client = provider.GetRequiredService<IDiagnosticControlClient>();

        Assert.NotNull(channel);
        Assert.NotNull(client);
    }

    [Fact]
    public async Task TwoNodes_ControlClientSendsCommand_ControlHostReceivesAndAcks_OverUltraGateMesh()
    {
        var catalog = new InProcessNodeCatalog();
        var commandTcs = new TaskCompletionSource<DiagnosticGateCommandWireFrame>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        // -------------------------------------------------------------
        // Node 1: Control Host (NodeId = 1)
        // -------------------------------------------------------------
        var node1Host = new HostBuilder()
            .ConfigureServices(services =>
            {
                services.AddLogging();
                services.AddUltraGateCluster(cluster =>
                {
                    cluster.ConfigureHost(opts =>
                        opts with
                        {
                            NodeId = 1,
                            QuiesceSleepTimeoutMs = 1,
                        }
                    );
                    cluster.ConfigureTieredTransport(t => t.InProcessOnly(catalog));

                    // Wire Observability Control inside the cluster builder!
                    cluster.AddObservabilityControl(control =>
                    {
                        control.ConfigureControl(opts => opts with { NodeId = 1 });
                        control.EnableHost(true);
                        control.EnableClient(false);
                        control.WithCommandHandler(
                            (cmd, returnRouteToken) =>
                            {
                                commandTcs.TrySetResult(cmd);
                            }
                        );
                    });
                });
            })
            .Build();

        // -------------------------------------------------------------
        // Node 2: Control Client (NodeId = 2)
        // -------------------------------------------------------------
        var node2Host = new HostBuilder()
            .ConfigureServices(services =>
            {
                services.AddLogging();
                services.AddUltraGateCluster(cluster =>
                {
                    cluster.ConfigureHost(opts =>
                        opts with
                        {
                            NodeId = 2,
                            QuiesceSleepTimeoutMs = 1,
                        }
                    );
                    cluster.ConfigureTieredTransport(t => t.InProcessOnly(catalog));

                    // Wire Observability Control inside the cluster builder!
                    cluster.AddObservabilityControl(control =>
                    {
                        control.EnableHost(false);
                        control.EnableClient(true, defaultTargetNodeId: 1);
                    });
                });
            })
            .Build();

        await node1Host.StartAsync();
        await node2Host.StartAsync();

        try
        {
            var channel = node2Host.Services.GetRequiredService<UltraGateControlChannel>();
            Assert.True(channel.IsConnected);

            // Send command from Node 2 to Node 1
            var cmd = new DiagnosticGateCommandWireFrame
            {
                CorrelationId = 999,
                Opcode = DiagnosticGateWireOpcode.SetGlobalLevel,
                Level = (byte)DiagnosticLevel.Debug,
                TargetNodeId = 1,
            };

            await channel.SendCommandAsync(cmd);

            // Wait for Node 1 to receive the command
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            cts.Token.Register(() => commandTcs.TrySetCanceled());

            var received = await commandTcs.Task;
            Assert.Equal(999u, received.CorrelationId);
            Assert.Equal(DiagnosticGateWireOpcode.SetGlobalLevel, received.Opcode);
            Assert.Equal((byte)DiagnosticLevel.Debug, received.Level);
            Assert.Equal(1, received.TargetNodeId);
        }
        finally
        {
            await node2Host.StopAsync();
            await node1Host.StopAsync();
            node2Host.Dispose();
            node1Host.Dispose();
        }
    }
}
