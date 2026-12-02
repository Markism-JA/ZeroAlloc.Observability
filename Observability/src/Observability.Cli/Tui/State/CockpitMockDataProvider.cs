using System.Diagnostics;
using Observability.Cli.Commands.Common;
using Observability.Core;
using Observability.Core.Egress;
using Observability.Core.Events;
using Observability.Reader.Client;
using Observability.Reader.Discovery;

namespace Observability.Cli.Tui.State;

/// <summary>
/// Provides high-fidelity simulated cluster telemetry for autonomous testing and --mock cockpit demonstrations.
/// </summary>
public sealed class CockpitMockDataProvider
{
    private static readonly string[] SampleMessages =
    [
        "Player 'Aegis_99' connected from 192.168.1.104 (Session 0x4A12)",
        "World chunk (42, -18) synchronized in 1.42ms",
        "Commerce escrow trade #98401 settled between Node 1 and Node 2",
        "Highway buffer capacity reached 85% high watermark (applying backpressure)",
        "Spatial indexing quadtree rebalanced (depth=8, entities=1,420)",
        "ClickHouse block compressed (8,192 rows -> 124.6 KB)",
        "Diagnostic gate override applied: Highway 3 -> Debug level",
        "Garbage collection generation 0 sweep completed in 0.18ms"
    ];

    private static readonly DiagnosticLevel[] SampleLevels =
    [
        DiagnosticLevel.Info,
        DiagnosticLevel.Info,
        DiagnosticLevel.Info,
        DiagnosticLevel.Warning,
        DiagnosticLevel.Info,
        DiagnosticLevel.Error,
        DiagnosticLevel.Info,
        DiagnosticLevel.Debug
    ];

    private readonly Random _rand = new(1337);
    private long _simulatedEventCount = 100;
    private double _simWorldDelta = 33.33;

    public static unsafe bool TryGetMockInspectionReport(ushort nodeId, out NodeInspectionReport report)
    {
        if (nodeId == 0 || nodeId > 16)
        {
            report = default;
            return false;
        }

        bool isActive = nodeId != 3;
        uint activeRings = nodeId switch
        {
            1 => 4u,
            2 => 2u,
            _ => 1u
        };

        var partitions = new[]
        {
            new NodePartitionReport(
                Segments.DaemonMetricsSegment,
                0x00000100,
                (nuint)sizeof(EgressDaemonMetrics),
                64,
                (nuint)sizeof(EgressDaemonMetrics)
            ),
            new NodePartitionReport(
                Segments.DaemonEventSegment,
                0x00000400,
                32_768,
                64,
                1024
            ),
            new NodePartitionReport(
                Segments.DriverMetricsSegment,
                0x00008400,
                4_096,
                64,
                64
            ),
            new NodePartitionReport(
                Segments.MetricSlabSegment,
                0x00009400,
                524_288,
                64,
                4096
            ),
            new NodePartitionReport(
                Segments.EventWindowSegment,
                0x00089400,
                2_097_152,
                64,
                65536
            ),
        };

        long nowTicks = Stopwatch.GetTimestamp();
        report = new NodeInspectionReport(
            NodeId: nodeId,
            Magic: 0x4F425331, // 'OBS1'
            AbiVersion: 1,
            TotalByteLength: 2_659_328,
            CreatedTimestampTicks: nowTicks - (Stopwatch.Frequency * 600),
            HeartbeatTicks: isActive ? nowTicks - (Stopwatch.Frequency / 50) : nowTicks - (Stopwatch.Frequency * 2),
            IsActive: isActive,
            ActiveRings: activeRings,
            Partitions: partitions
        );
        return true;
    }

    public void SeedInitialState(CockpitTuiState state, ObservabilityContext? obsContext = null)
    {
        lock (state.Lock)
        {
            // 1. Initial Discovered Nodes
            state.DiscoveredNodes.Clear();
            state.DiscoveredNodes.Add(new NodeSummaryModel(1, "ACTIVE", "14ms", true, true, true, true, true, 4));
            state.DiscoveredNodes.Add(new NodeSummaryModel(2, "ACTIVE", "38ms", true, true, true, true, true, 2));
            state.DiscoveredNodes.Add(new NodeSummaryModel(3, "STALE", "1.4s", true, false, true, true, false, 1));
            state.SelectedNodeId = 1;

            // 1b. Initial Topology Transitions
            state.TopologyTransitions.Clear();
            var baseUtc = DateTime.UtcNow.AddSeconds(-45);
            state.TopologyTransitions.Add(new TopologyTransitionModel(baseUtc.AddSeconds(35), 3, NodeTransitionType.BecameStale));
            state.TopologyTransitions.Add(new TopologyTransitionModel(baseUtc.AddSeconds(12), 3, NodeTransitionType.Attached));
            state.TopologyTransitions.Add(new TopologyTransitionModel(baseUtc.AddSeconds(5), 2, NodeTransitionType.Attached));
            state.TopologyTransitions.Add(new TopologyTransitionModel(baseUtc, 1, NodeTransitionType.Attached));

            // 1c. Initial Control Plane States & Audit Log
            state.NodeControlStates[1] = new NodeControlStateModel(DiagnosticLevel.Info, false, "READY (MOCK)");
            state.NodeControlStates[2] = new NodeControlStateModel(DiagnosticLevel.Info, true, "READY (MOCK)");
            state.NodeControlStates[3] = new NodeControlStateModel(DiagnosticLevel.Warning, false, "STALE (MOCK)");
            if (state.AuditLog.Count == 0)
            {
                state.AuditLog.Add(new RpcAuditRecord(baseUtc.AddSeconds(20), 2, "SetSuppression(ON)", 0, "02 01 01 00 [ACK:OK]", DiagnosticLevel.Info, true));
                state.AuditLog.Add(new RpcAuditRecord(baseUtc.AddSeconds(8), 1, "SetGlobalLevel(Info)", 0, "01 00 02 00 [ACK:OK]", DiagnosticLevel.Info, false));
            }

            // 2. Initial Highways for Node 1
            state.ActiveHighways.Clear();
            state.ActiveHighways.Add(new HighwaySummaryModel(0, "HEALTHY", "MainGameLoopWorker", 1001, 0));
            state.ActiveHighways.Add(new HighwaySummaryModel(1, "HEALTHY", "CommerceEscrowWorker", 1002, 0));
            state.ActiveHighways.Add(new HighwaySummaryModel(2, "HEALTHY", "SpatialSyncWorker", 1003, 0));
            state.ActiveHighways.Add(new HighwaySummaryModel(3, "DEGRADED", "PhysicsWorker", 1004, 18));

            // 3. Initial Egress Drivers
            state.DriverSlots.Clear();
            state.DriverSlots.Add(new DriverSummaryModel(1, 1, 0x10, "ClickHouseEgressDriver", 1540, 154000, 42_500_000, 1.2, 8192, 128, 4));
            state.DriverSlots.Add(new DriverSummaryModel(1, 2, 0x20, "PrometheusGatewayDriver", 820, 41000, 5_200_000, 0.7, 50, 200, 0));
            state.DriverSlots.Add(new DriverSummaryModel(2, 1, 0x30, "KafkaAuditStreamDriver", 2100, 210000, 88_900_000, 2.4, 16384, 64, 1));
            state.DriverSlots.Add(new DriverSummaryModel(3, 1, 0x40, "IdleArchiveDriver", 0, 0, 0, 0.0, 0, 0, 0));

            // 4. Initial Metric Slots
            state.MetricSlots.Clear();
            state.MetricSlots[0x305D1556] = new MetricSlotModel
            {
                MetricTypeId = 0x305D1556,
                OriginNodeId = 1,
                HighwayId = 0,
                StructName = "WorldSimulationMetric",
                ClickHouseTable = "metrics_world_simulation",
                ActiveValue = 33.33,
                DeltaPerSec = 0,
                LastUpdatedNs = (DateTime.UtcNow.Ticks - DateTime.UnixEpoch.Ticks) * 100L
            };
            state.MetricSlots[0xD0066128] = new MetricSlotModel
            {
                MetricTypeId = 0xD0066128,
                OriginNodeId = 1,
                HighwayId = 1,
                StructName = "HighwayThroughputMetric",
                ClickHouseTable = "metrics_highway_throughput",
                ActiveValue = 18450,
                DeltaPerSec = 310,
                LastUpdatedNs = (DateTime.UtcNow.Ticks - DateTime.UnixEpoch.Ticks) * 100L
            };
            state.MetricSlots[0xE12F5D5] = new MetricSlotModel
            {
                MetricTypeId = 0xE12F5D5,
                OriginNodeId = 2,
                HighwayId = 255,
                StructName = "ProbeDaemonMetric",
                ClickHouseTable = "metrics_daemon_pipeline",
                ActiveValue = 1420,
                DeltaPerSec = 25,
                LastUpdatedNs = (DateTime.UtcNow.Ticks - DateTime.UnixEpoch.Ticks) * 100L
            };

            // 5. Initial Events
            long baseNs = (DateTime.UtcNow.Ticks - DateTime.UnixEpoch.Ticks) * 100L - 10_000_000_000L;
            for (int i = 0; i < 40; i++)
            {
                int idx = i % SampleMessages.Length;
                state.AddEvent(new EventEnvelope
                {
                    TimestampNs = baseNs + (i * 250_000_000L),
                    NodeId = (ushort)((i % 2) + 1),
                    HighwayId = (byte)(i % 4),
                    Level = (byte)SampleLevels[idx],
                    TemplateId = (uint)(0x100 + idx),
                    Arg0 = (ulong)(1000 + i),
                    Arg1 = (ulong)_rand.Next(100, 9999)
                });
            }

            // 6. Initial Daemon Vitals
            state.HasDaemonMetrics = true;
            state.CurrentDaemonMetrics = new EgressDaemonMetrics
            {
                NodeId = 1,
                CurrentEpoch = 44,
                ActiveRingCount = 4,
                MaxRingFillBps = 1850,
                TotalBatchesDrained = 4460,
                TotalBytesDrained = 136_600_000,
                TotalFlushes = 4460,
                TotalIdleSweeps = 1240,
                LastSweepDurationTicks = 3200,
                LastFlushDurationTicks = 18500
            };

            // 7. Initial DEVT Diagnostic Events
            state.DaemonEventsBuffer.Clear();
            state.DaemonEventsBuffer.Add(new DaemonDiagnosticEvent
            {
                TimestampTicks = baseNs + 1_000_000_000L,
                CurrentEpoch = 42,
                Kind = DaemonEventKind.DriverFlushed,
                DriverId = 1,
                ContextData = 42,
                LastErrorCode = 0,
                ConsecutiveFailures = 0
            });
            state.DaemonEventsBuffer.Add(new DaemonDiagnosticEvent
            {
                TimestampTicks = baseNs + 5_000_000_000L,
                CurrentEpoch = 43,
                Kind = DaemonEventKind.DriverAutoDisabled,
                DriverId = 2,
                ContextData = 0,
                LastErrorCode = 10061,
                ConsecutiveFailures = 5
            });
            state.DaemonEventsBuffer.Add(new DaemonDiagnosticEvent
            {
                TimestampTicks = baseNs + 8_000_000_000L,
                CurrentEpoch = 44,
                Kind = DaemonEventKind.DriverFlushed,
                DriverId = 1,
                ContextData = 35,
                LastErrorCode = 0,
                ConsecutiveFailures = 0
            });
        }
    }

    public void Tick(CockpitTuiState state)
    {
        lock (state.Lock)
        {
            if (state.IsPaused) return;

            long nowNs = (DateTime.UtcNow.Ticks - DateTime.UnixEpoch.Ticks) * 100L;

            // 1. Emit 1-3 new synthetic events per tick
            int newEventsCount = _rand.Next(1, 4);
            for (int e = 0; e < newEventsCount; e++)
            {
                int sampleIdx = _rand.Next(SampleMessages.Length);
                ushort nodeId = state.IsolatedNodeId ?? (ushort)(_rand.Next(2) + 1);
                byte hwyId = state.FilterHighwayId ?? (byte)_rand.Next(4);
                var lvl = SampleLevels[sampleIdx];
                if ((byte)lvl > (byte)state.FilterMinLevel) continue;
                if (state.FilterMaxLevel != DiagnosticLevel.Off && (byte)lvl < (byte)state.FilterMaxLevel) continue;

                uint tid = state.FilterTemplateId != 0 ? state.FilterTemplateId : (uint)(0x100 + sampleIdx);
                ulong arg0 = (ulong)++_simulatedEventCount;
                ulong arg1 = (ulong)_rand.Next(1000, 99999);

                if (state.FilterArg0Mask != 0 && (arg0 & state.FilterArg0Mask) != state.FilterArg0Expected) continue;
                if (state.FilterArg1Mask != 0 && (arg1 & state.FilterArg1Mask) != state.FilterArg1Expected) continue;

                state.AddEvent(new EventEnvelope
                {
                    TimestampNs = nowNs + (e * 1_000_000L),
                    NodeId = nodeId,
                    HighwayId = hwyId,
                    Level = (byte)lvl,
                    TemplateId = tid,
                    Arg0 = arg0,
                    Arg1 = arg1
                });
            }

            // 2. Mutate metric slots with slight realistic jitter
            if (state.MetricSlots.TryGetValue(0x305D1556, out var simMetric))
            {
                _simWorldDelta = Math.Clamp(_simWorldDelta + (_rand.NextDouble() - 0.49) * 0.5, 30.0, 36.6);
                simMetric.ActiveValue = _simWorldDelta;
                simMetric.LastUpdatedNs = nowNs;
            }

            if (state.MetricSlots.TryGetValue(0xD0066128, out var hwyMetric))
            {
                hwyMetric.ActiveValue += _rand.Next(10, 40);
                hwyMetric.DeltaPerSec = _rand.Next(250, 380);
                hwyMetric.LastUpdatedNs = nowNs;
            }

            // 3. Mutate driver stats
            if (state.DriverSlots.Count > 0)
            {
                var d = state.DriverSlots[0];
                state.DriverSlots[0] = d with
                {
                    BatchesProcessed = d.BatchesProcessed + 1,
                    ItemsProcessed = d.ItemsProcessed + (ulong)_rand.Next(50, 150),
                    BytesEgressed = d.BytesEgressed + (ulong)_rand.Next(15000, 45000)
                };
            }

            // 4. Mutate daemon vitals & emit occasional DEVT events
            if (state.HasDaemonMetrics)
            {
                var cur = state.CurrentDaemonMetrics;
                state.CurrentDaemonMetrics = cur with
                {
                    NodeId = state.SelectedNodeId > 0 ? state.SelectedNodeId : (ushort)1,
                    TotalBatchesDrained = cur.TotalBatchesDrained + 1,
                    TotalFlushes = cur.TotalFlushes + 1,
                    TotalBytesDrained = cur.TotalBytesDrained + (ulong)_rand.Next(15000, 45000),
                    LastSweepDurationTicks = (long)_rand.Next(2800, 3600)
                };

                // Emit periodic DEVT event
                if (_rand.Next(6) == 0)
                {
                    state.DaemonEventsBuffer.Add(new DaemonDiagnosticEvent
                    {
                        TimestampTicks = nowNs,
                        CurrentEpoch = (ulong)(cur.TotalBatchesDrained / 100),
                        Kind = DaemonEventKind.DriverFlushed,
                        DriverId = 1,
                        ContextData = (uint)_rand.Next(25, 75),
                        LastErrorCode = 0,
                        ConsecutiveFailures = 0
                    });

                    if (state.DaemonEventsBuffer.Count > 100)
                    {
                        state.DaemonEventsBuffer.RemoveAt(0);
                    }
                }
            }
        }
    }
}
