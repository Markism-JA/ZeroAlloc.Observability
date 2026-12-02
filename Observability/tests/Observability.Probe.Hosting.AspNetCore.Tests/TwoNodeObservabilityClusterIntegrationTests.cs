using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Observability.Core;
using Observability.Core.Control;
using Observability.Egress.Hosting.AspNetCore.Extensions;
using Observability.Probe.Hosting.AspNetCore.Extensions;
using Observability.Runtime.Egress.Hosting;
using Observability.Runtime.Probe.Hosting;
using UltraGate.Bridge.Control;
using UltraGate.Bridge.Probe;
using UltraGate.Cluster.Hosting.AspNetCore.Extensions;
using UltraGate.DataPlane.Cluster.Drivers.InProcess;
using UltraGate.DataPlane.Cluster.Hosting;

namespace Observability.Probe.Hosting.AspNetCore.Tests;

public class TwoNodeObservabilityClusterIntegrationTests
{
    [Fact]
    public async Task TwoNodes_StreamTelemetryAndActuateGate_OverInProcessMesh()
    {
        var sharedCatalog = new InProcessNodeCatalog();
        UltraGateControlChannel? controlChannel = null;

        // -------------------------------------------------------------
        // Node 1: Probe Node (NodeId = 1)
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
                    cluster.ConfigureTieredTransport(t => t.InProcessOnly(sharedCatalog));

                    // CRITICAL: Bind Probe command ingress during Assembly Phase before router seals
                    cluster.ConfigureRoutes(
                        (protocolBuilder, _, sp) =>
                        {
                            var probeEnv = sp.GetRequiredService<ProbeHostEnvironment>();
                            probeEnv.BindIngress(protocolBuilder);
                        }
                    );
                });

                services.AddObservabilityProbe(probe =>
                {
                    probe.ConfigureProbe(opts =>
                        opts with
                        {
                            NodeId = 1,
                            HighwayCount = 1,
                            FlushIntervalMs = 10,
                            InitialLevel = DiagnosticLevel.Info,
                        }
                    );
                });
            })
            .Build();

        // -------------------------------------------------------------
        // Node 2: Egress & Control Node (NodeId = 2)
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
                    cluster.ConfigureTieredTransport(t => t.InProcessOnly(sharedCatalog));

                    // Bind ACK ingress route during the Assembly Phase before the router seals
                    cluster.ConfigureRoutes(
                        (protocolBuilder, _) =>
                        {
                            controlChannel = new UltraGateControlChannel(targetNodeId: 1);
                            controlChannel.BindIngress(protocolBuilder);
                        }
                    );
                });

                services.AddObservabilityEgress(egress =>
                {
                    egress.ConfigureEgress(opts => opts with { NodeId = 2, FlushIntervalMs = 10 });
                });
            })
            .Build();

        await node1Host.StartAsync();
        await node2Host.StartAsync();

        try
        {
            // Attach live unmanaged OOB egress context and arm the channel
            var node2ClusterHost = node2Host.Services.GetRequiredService<ClusterHost>();
            controlChannel!.AttachEgress(node2ClusterHost.AcquireOutOfBandEgressContext());
            await controlChannel.ConnectAsync();

            var node1ProbeHost = node1Host.Services.GetRequiredService<ProbeHost>();
            var node2EgressHost = node2Host.Services.GetRequiredService<EgressHost>();

            // 1. Emit telemetry event on Node 1 out-of-band lane
            bool emitted = node1ProbeHost.OutOfBand.TryEmit(
                DiagnosticLevel.Info,
                templateId: 0x10001,
                arg0: 42,
                arg1: 84
            );
            Assert.True(emitted);

            // Wait briefly for Probe aggregator daemon to flush to UltraGate and EgressHost to ingest
            await Task.Delay(100);

            // 2. Control plane actuation: Node 2 sends DiagnosticGate command to Node 1 over UltraGate
            var command = new DiagnosticGateCommandWireFrame
            {
                CorrelationId = 101,
                Opcode = DiagnosticGateWireOpcode.SetGlobalLevel,
                Level = (byte)DiagnosticLevel.Debug,
                TargetNodeId = 1,
            };

            await controlChannel.SendCommandAsync(command);

            // Receive synchronous ACK back from Node 1
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var ack = await controlChannel.ReceiveAckAsync(cts.Token);

            Assert.Equal(101u, ack.CorrelationId);
            Assert.Equal(DiagnosticStatusCode.Ok, ack.StatusCode);
            Assert.Equal(DiagnosticGateWireOpcode.SetGlobalLevel, ack.OpCode);
            Assert.Equal(1, ack.RespondingNodeId);
            Assert.Equal((byte)DiagnosticLevel.Debug, ack.ActiveLevel);

            // Verify Node 1's actual Gate state was updated
            unsafe
            {
                Assert.Equal((byte)DiagnosticLevel.Debug, node1ProbeHost.Gate->GlobalLevel);
            }
        }
        finally
        {
            controlChannel?.Dispose();

            await node1Host.StopAsync();
            await node2Host.StopAsync();

            node1Host.Dispose();
            node2Host.Dispose();
        }
    }
}
