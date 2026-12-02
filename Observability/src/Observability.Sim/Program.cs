using System.Diagnostics;
using System.Runtime.CompilerServices;
using Observability.Core;
using Observability.Core.Control;
using Observability.Probe.Primitives;
using Observability.Probe.Primitives.Events.Highway;
using Observability.Probe.Primitives.Events.OutOfBand;
using Observability.Probe.Primitives.Metric;
using Observability.Runtime.Control;
using Observability.Runtime.Control.Driver;
using Observability.Runtime.Control.Router;
using Observability.Runtime.Control.Sink;
using Observability.Runtime.Control.Uds;
using Observability.Runtime.Egress;
using Observability.Runtime.Egress.Hosting;
using Observability.Runtime.Egress.Sink;
using Observability.Runtime.Probe.Hosting;
using Observability.Runtime.Probe.Sinks;
using Observability.Sample.Definitions;
using Platform.Time;

namespace Observability.Sim;

public static class Program
{
    private const ushort NodeId = 30;
    private const byte MainHighwayId = 0;
    private const int TargetSimulationFps = 30;

    // Shared simulation telemetry state
    private static volatile int _activePlayerCount = 48;
    private static volatile int _activeChunkCount = 64;
    private static long _lastMeasuredTickNs = 1_200_000;
    private static double _lastFrameDeltaMs = 33.33;
    private static ulong _totalEventsEmitted = 0;
    private static ulong _droppedEventsCount = 0;
    private static volatile bool _triggerAoeBurst = false;
    private static volatile bool _triggerTickHitch = false;

    public static async Task Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine("==================================================================");
        Console.WriteLine("    Echoes Observability Pipeline: Production Simulation Mesh     ");
        Console.WriteLine("==================================================================");
        Console.ResetColor();

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        // =====================================================================
        // 1. BOOT EGRESS FABRIC (Shared Memory SPSC Rings & Sweeper Daemon)
        // =====================================================================
        Console.WriteLine("[1/3] Booting Egress Fabric...");
        var egressOptions = EgressHostOptions.Default with
        {
            NodeId = NodeId,
            SegmentName = $"observability_telemetry_node{NodeId}",
            InboundPortCount = 2, // Port 0: Events, Port 1: Metrics
            FlushIntervalMs = 5,
        };

        using var egress = EgressBootstrapper.Boot(egressOptions);
        SimulatorBridge.EventIngestSink = egress.AcquireIngestSink(0);
        SimulatorBridge.MetricIngestSink = egress.AcquireIngestSink(1);

        Console.WriteLine($"      -> Egress active on segment: '{egress.SegmentName}'");

        // =====================================================================
        // 2. BOOT CONTROL PLANE (RPC Router via Domain Socket)
        // =====================================================================
        Console.WriteLine("[2/3] Initializing Control Plane RPC Mesh...");
        var driverRegistry = new ControlDriverRegistry();
        var commandSink = SimulatorBridge.CreateCommandSink();

        using var control = ControlBootstrapper.Boot(
            driverRegistry,
            in commandSink,
            out var ackSink,
            ControlOptions.Default with
            {
                NodeId = NodeId,
            },
            UdsControlDriverOptions.Default with
            {
                Enabled = true,
                SocketPath = $"/tmp/echoes_control_node{NodeId}.sock",
            }
        );

        SimulatorBridge.ControlAckSink = ackSink;
        Console.WriteLine($"      -> Control Router online on Node {control.NodeId}");

        // =====================================================================
        // 3. ASSEMBLE PROBE SINKS & BOOT PROBE HOST
        // =====================================================================
        Console.WriteLine("[3/3] Assembling Probe C-ABI Sinks & Booting Host...");
        var probeSinks = SimulatorBridge.CreateProbeSinks();

        var probeOptions = new ProbeHostOptions
        {
            NodeId = NodeId,
            HighwayCount = 4,
            InitialLevel = DiagnosticLevel.Trace,
            EnableDaemonMetrics = true,
        };

        var probeHost = new ProbeHost(in probeSinks, probeOptions);
        SimulatorBridge.ProbeHostInstance = probeHost;
        probeHost.Start();

        Console.WriteLine(
            $"      -> Probe Host online. Gate initialized to {probeOptions.InitialLevel}"
        );

        PrintControlGuide();

        // =====================================================================
        // 4. RUN SIMULATION WORKERS
        // =====================================================================
        var highwayTask = Task.Run(() => RunAuthoritativeGameLoop(probeHost, cts.Token));
        var oobTask = Task.Run(() => RunCommerceEscrowWorker(probeHost, cts.Token));
        var metricTask = Task.Run(() => RunMetricSamplerWorker(probeHost, cts.Token));
        var inputTask = Task.Run(() => RunInteractiveControl(commandSink, cts.Token));

        await Task.WhenAll(highwayTask, oobTask, metricTask, inputTask);

        // =====================================================================
        // 5. TEARDOWN
        // =====================================================================
        Console.WriteLine("\nTearing down pipeline components...");
        SimulatorBridge.ProbeHostInstance = null;
        probeHost.Dispose();
        control.Dispose();
        egress.Dispose();
        Console.WriteLine("Pipeline shutdown cleanly.");
    }

    private static void PrintControlGuide()
    {
        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.WriteLine("------------------------------------------------------------------");
        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine("Simulation Controls:");
        Console.WriteLine(" [G] Set Gate to WARNING      [T] Set Gate to TRACE");
        Console.WriteLine(" [B] Trigger Boss AoE Burst   [S] Inject 45ms Tick Hitch");
        Console.WriteLine(" [Ctrl+C] Clean Teardown");
        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.WriteLine("------------------------------------------------------------------\n");
        Console.ResetColor();
    }

    // =========================================================================
    // WORKER 1: HIGHWAY SIMULATION LOOP (Authoritative 30 FPS Engine Loop)
    // =========================================================================
    private static void RunAuthoritativeGameLoop(ProbeHost probeHost, CancellationToken ct)
    {
        var highwayCtx = probeHost.CreateHighwayContext(MainHighwayId);
        var rng = new Random();

        var activePeers = new List<ushort> { 1001, 1002, 1003, 1004, 1005, 1006, 1007, 1008 };
        ushort nextPeerId = 1100;
        uint bossId = 9001;
        float bossHp = 250_000f;

        long ticksPerFrame = Stopwatch.Frequency / TargetSimulationFps;
        long nextTickTimestamp = Stopwatch.GetTimestamp();
        long lastFrameTimestamp = nextTickTimestamp;
        uint tickCounter = 0;

        while (!ct.IsCancellationRequested)
        {
            long frameStart = Stopwatch.GetTimestamp();
            _lastFrameDeltaMs = (frameStart - lastFrameTimestamp) * 1000.0 / Stopwatch.Frequency;
            lastFrameTimestamp = frameStart;
            tickCounter++;

            // --- 1. Session Churn ---
            if (tickCounter % 90 == 0)
            {
                if (activePeers.Count < 64 && rng.Next(0, 3) == 0)
                {
                    ushort newPeer = nextPeerId++;
                    activePeers.Add(newPeer);
                    highwayCtx.PeerConnected(
                        peerId: newPeer,
                        channelId: (byte)rng.Next(1, 4),
                        isEncrypted: true,
                        protocolVer: 4
                    );
                    Interlocked.Increment(ref _totalEventsEmitted);
                }
                else if (activePeers.Count > 4 && rng.Next(0, 5) == 0)
                {
                    ushort leavingPeer = activePeers[rng.Next(activePeers.Count)];
                    activePeers.Remove(leavingPeer);
                    highwayCtx.Info(0x000100F0, arg0: leavingPeer, arg1: tickCounter);
                    Interlocked.Increment(ref _totalEventsEmitted);
                }
                _activePlayerCount = activePeers.Count;
            }

            // --- 2. Combat Phase Simulation ---
            if (_triggerAoeBurst)
            {
                _triggerAoeBurst = false;
                foreach (var peer in activePeers)
                {
                    float aoeDamage = 450f + (rng.NextSingle() * 150f);
                    highwayCtx.CombatHit(
                        entityId: bossId,
                        targetId: peer,
                        damage: (float)Math.Round(aoeDamage, 2),
                        pingDelta: (sbyte)GenerateNetworkJitter(rng, basePing: 32)
                    );
                    Interlocked.Increment(ref _totalEventsEmitted);
                }
            }
            else
            {
                int attacksThisTick = rng.Next(1, Math.Min(4, activePeers.Count));
                for (int i = 0; i < attacksThisTick; i++)
                {
                    uint attacker = activePeers[rng.Next(activePeers.Count)];
                    bool isCrit = rng.Next(0, 10) == 0;
                    float baseDamage = isCrit ? rng.Next(180, 320) : rng.Next(40, 95);

                    bossHp = Math.Max(0, bossHp - baseDamage);

                    highwayCtx.CombatHit(
                        entityId: attacker,
                        targetId: bossId,
                        damage: (float)Math.Round(baseDamage, 2),
                        pingDelta: (sbyte)GenerateNetworkJitter(rng, basePing: 24)
                    );
                    Interlocked.Increment(ref _totalEventsEmitted);
                }
            }

            if (bossHp <= 0)
            {
                bossHp = 250_000f;
                highwayCtx.Info(0x000100AA, arg0: bossId, arg1: tickCounter);
                Interlocked.Increment(ref _totalEventsEmitted);
            }

            if (tickCounter % 150 == 0)
            {
                highwayCtx.Info(0x00010099, arg0: (uint)activePeers.Count, arg1: tickCounter);
                Interlocked.Increment(ref _totalEventsEmitted);
            }

            // --- 3. Hitch Injection ---
            if (_triggerTickHitch)
            {
                _triggerTickHitch = false;
                Thread.Sleep(45);
            }

            long frameEnd = Stopwatch.GetTimestamp();
            _lastMeasuredTickNs = (long)(
                (frameEnd - frameStart) * (1_000_000_000.0 / Stopwatch.Frequency)
            );

            // --- 4. Frame Pacer ---
            nextTickTimestamp += ticksPerFrame;
            PaceFrame(nextTickTimestamp);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void PaceFrame(long targetTimestamp)
    {
        while (true)
        {
            long current = Stopwatch.GetTimestamp();
            long diff = targetTimestamp - current;
            if (diff <= 0)
                break;

            int msRemaining = (int)(diff * 1000 / Stopwatch.Frequency);
            if (msRemaining > 2)
            {
                Thread.Sleep(msRemaining - 1);
            }
            else
            {
                Thread.SpinWait(50);
            }
        }
    }

    private static int GenerateNetworkJitter(Random rng, int basePing)
    {
        double u1 = 1.0 - rng.NextDouble();
        double u2 = 1.0 - rng.NextDouble();
        double randStdNormal = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Sin(2.0 * Math.PI * u2);
        int jitter = (int)(randStdNormal * 6.0);
        return Math.Clamp(basePing + jitter, 8, 250);
    }

    // =========================================================================
    // WORKER 2: OUT-OF-BAND COMMERCE & STATE TRANSITION WORKER
    // =========================================================================
    private static void RunCommerceEscrowWorker(ProbeHost probeHost, CancellationToken ct)
    {
        var oobCtx = probeHost.OutOfBand;
        ulong transactionSeq = 500_000;
        var rng = new Random();

        ReadOnlySpan<uint> tradeItems = [10001, 10002, 10045, 20009, 30012];

        const byte StateInitiated = 1;
        const byte StateEscrowLocked = 2;
        const byte StateSettled = 3;
        const byte StateRolledBack = 4;

        while (!ct.IsCancellationRequested)
        {
            transactionSeq++;
            uint item = tradeItems[rng.Next(tradeItems.Length)];
            ushort qty = (ushort)rng.Next(1, 5);

            // 1. Transaction initiated -> Enter Escrow
            oobCtx.RecordStateTransition(
                0x00020001,
                fromState: StateInitiated,
                toState: StateEscrowLocked,
                entityId: transactionSeq
            );

            // 2. Settlement verification (5% rollback rate)
            bool isFraudOrOverdrawn = rng.Next(0, 20) == 0;
            byte status = (byte)(isFraudOrOverdrawn ? 0 : 1);

            oobCtx.TryItemTransacted(
                transactionId: transactionSeq,
                itemId: item,
                quantity: qty,
                status: status
            );

            // 3. Final State Commit
            oobCtx.RecordStateTransition(
                0x00020002,
                fromState: StateEscrowLocked,
                toState: isFraudOrOverdrawn ? StateRolledBack : StateSettled,
                entityId: transactionSeq
            );

            Interlocked.Add(ref _totalEventsEmitted, 3);
            Thread.Sleep(rng.Next(40, 95));
        }
    }

    // =========================================================================
    // WORKER 3: SYSTEM METRICS REGISTRY SAMPLER
    // =========================================================================
    private static unsafe void RunMetricSamplerWorker(ProbeHost probeHost, CancellationToken ct)
    {
        // 1. Lease slots using the generated 32-bit FNV-1a metric type IDs
        MetricSnapshotSlot* worldSlot = probeHost.MetricRegistry.LeaseSlot(
            metricTypeId: WorldSimulationMetric.MetricTypeId, // 0x305D1556U (811406678)
            nodeId: NodeId,
            highwayId: 0,
            payloadSize: (byte)sizeof(WorldSimulationMetric)
        );

        MetricSnapshotSlot* hwySlot = probeHost.MetricRegistry.LeaseSlot(
            metricTypeId: HighwayThroughputMetric.MetricTypeId, // 0xD0066128U (3490079016)
            nodeId: NodeId,
            highwayId: 1,
            payloadSize: (byte)sizeof(HighwayThroughputMetric)
        );

        if (worldSlot == null || hwySlot == null)
        {
            Console.WriteLine("[ERROR] Failed to lease telemetry metric slots!");
            return;
        }

        ulong lastReportedEvents = 0;

        while (!ct.IsCancellationRequested)
        {
            Thread.Sleep(1000);

            // Sample true epoch nanoseconds from the gate clock (fallback to TSC)
            long nowNs = PlatformClock.NowNs(&probeHost.Gate->Clock);
            if (nowNs <= 0)
                nowNs = NativeTsc.NowNs();

            // 2. Commit World Metric via Seqlock write scope
            var worldMetric = new WorldSimulationMetric
            {
                ActiveEntities = (uint)_activePlayerCount,
                ActiveChunks = (uint)_activeChunkCount,
                TickExecutionNs = (ulong)Volatile.Read(ref _lastMeasuredTickNs),
                FrameDeltaMs = Volatile.Read(ref _lastFrameDeltaMs),
            };

            using (var scope = worldSlot->OpenWrite<WorldSimulationMetric>(nowNs))
            {
                scope.Value = worldMetric;
            }

            // 3. Commit Highway Metric via Seqlock write scope
            ulong currentEvents = Interlocked.Read(ref _totalEventsEmitted);
            ulong deltaEvents = currentEvents - lastReportedEvents;
            lastReportedEvents = currentEvents;

            float saturation = Math.Clamp(deltaEvents / 1500.0f, 0.05f, 0.99f);

            var hwyMetric = new HighwayThroughputMetric
            {
                MessagesProcessed = currentEvents,
                DroppedMessages = Interlocked.Read(ref _droppedEventsCount),
                SaturationRatio = (float)Math.Round(saturation, 2),
                QueueDepth = (uint)(deltaEvents / 15),
            };

            using (var scope = hwySlot->OpenWrite<HighwayThroughputMetric>(nowNs))
            {
                scope.Value = hwyMetric;
            }

            RenderTelemetryDashboard(worldMetric, hwyMetric, deltaEvents);
        }
    }

    private static void RenderTelemetryDashboard(
        in WorldSimulationMetric world,
        in HighwayThroughputMetric hwy,
        ulong eventsPerSec
    )
    {
        string statusColor =
            world.FrameDeltaMs > 40.0
                ? "\u001b[31m[DEGRADED]\u001b[0m"
                : "\u001b[32m[HEALTHY]\u001b[0m";
        Console.WriteLine(
            $"[NODE {NodeId}] {statusColor} "
                + $"Frame: {world.FrameDeltaMs, 5:F1}ms (Tick: {world.TickExecutionNs / 1_000_000.0, 4:F2}ms) | "
                + $"Peers: {world.ActiveEntities, 2} | "
                + $"Egress: {eventsPerSec, 4} ev/s | "
                + $"Sat: {hwy.SaturationRatio * 100, 4:F0}% | "
                + $"Queue: {hwy.QueueDepth, 2}"
        );
    }

    // =========================================================================
    // WORKER 4: INTERACTIVE OPERATOR & CHAOS CONTROL
    // =========================================================================
    private static void RunInteractiveControl(
        UnmanagedCommandSink commandSink,
        CancellationToken ct
    )
    {
        uint correlationCounter = 1;

        while (!ct.IsCancellationRequested)
        {
            if (!Console.IsInputRedirected && Console.KeyAvailable)
            {
                var key = Console.ReadKey(intercept: true);
                switch (key.Key)
                {
                    case ConsoleKey.G:
                        SendCommand(commandSink, correlationCounter++, DiagnosticLevel.Warning);
                        Console.WriteLine(
                            "\n\u001b[33m[OPERATOR] Gate set to WARNING -> Debug/Info filtered at source.\u001b[0m"
                        );
                        break;

                    case ConsoleKey.T:
                        SendCommand(commandSink, correlationCounter++, DiagnosticLevel.Trace);
                        Console.WriteLine(
                            "\n\u001b[32m[OPERATOR] Gate set to TRACE -> Full telemetry capture enabled.\u001b[0m"
                        );
                        break;

                    case ConsoleKey.B:
                        _triggerAoeBurst = true;
                        Console.WriteLine(
                            "\n\u001b[35m[CHAOS] Injected Boss Raid-Wide AoE Burst (Ring saturation test).\u001b[0m"
                        );
                        break;

                    case ConsoleKey.S:
                        _triggerTickHitch = true;
                        Console.WriteLine(
                            "\n\u001b[31m[CHAOS] Injected 45ms Engine Stall (Latency/Hitch detection test).\u001b[0m"
                        );
                        break;
                }
            }

            Thread.Sleep(80);
        }
    }

    private static void SendCommand(
        UnmanagedCommandSink sink,
        uint correlationId,
        DiagnosticLevel level
    )
    {
        var cmd = new DiagnosticGateCommandWireFrame
        {
            CorrelationId = correlationId,
            Opcode = DiagnosticGateWireOpcode.SetGlobalLevel,
            Level = (byte)level,
            TargetNodeId = NodeId,
        };
        sink.Enqueue(returnRouteToken: 1234, in cmd);
    }
}

// =============================================================================
// UNMANAGED BRIDGES & C-ABI TRAMPOLINES
// =============================================================================

internal static unsafe class SimulatorBridge
{
    public static UnmanagedEgressIngestSink EventIngestSink;
    public static UnmanagedEgressIngestSink MetricIngestSink;
    public static UnmanagedAckSink ControlAckSink;
    public static ProbeHost? ProbeHostInstance;

    public static UnmanagedCommandSink CreateCommandSink()
    {
        return new UnmanagedCommandSink(null, &OnCommandReceived);
    }

    public static ProbeSinks CreateProbeSinks()
    {
        return new ProbeSinks(
            EventSink: new UnmanagedObservabilityBatchSink(&OnEventBatchEmit),
            MetricSink: new UnmanagedObservabilityBatchSink(&OnMetricBatchEmit),
            FlushSink: new UnmanagedFlushSink(&OnFlush),
            GateSink: new UnmanagedGateSink(
                &OnGlobalGateChanged,
                &OnHighwayGateChanged,
                &OnGateOverridesCleared,
                null
            ),
            GateResponseSink: new UnmanagedGateResponseSink(&OnGateResponseAck)
        );
    }

    private static void OnEventBatchEmit(byte* batchPtr, int totalWireBytes, void* context)
    {
        EventIngestSink.Enqueue(batchPtr, totalWireBytes);
    }

    private static void OnMetricBatchEmit(byte* batchPtr, int totalWireBytes, void* context)
    {
        MetricIngestSink.Enqueue(batchPtr, totalWireBytes);
    }

    private static void OnFlush(void* context) { }

    private static void OnGateResponseAck(
        ushort returnRouteToken,
        DiagnosticAckWireFrame* pAck,
        void* context
    )
    {
        if (returnRouteToken == 1234)
            return;

        if (pAck != null && ControlAckSink.IsBound)
        {
            ControlAckSink.Ack(returnRouteToken, *pAck);
        }
    }

    private static int OnCommandReceived(
        void* context,
        ushort returnRouteToken,
        DiagnosticGateCommandWireFrame* pCmd
    )
    {
        if (pCmd == null || ProbeHostInstance == null)
            return 0;

        ProbeHostInstance.GateController.IngestGateCommand(pCmd, returnRouteToken);
        return 1;
    }

    private static void OnGlobalGateChanged(ushort nodeId, DiagnosticLevel level, void* context)
    {
        Console.WriteLine($"\n[ACTUATION] Node {nodeId} Global Gate mutated to: {level}");
    }

    private static void OnHighwayGateChanged(
        ushort nodeId,
        byte highwayId,
        DiagnosticLevel level,
        void* context
    )
    {
        Console.WriteLine(
            $"\n[ACTUATION] Node {nodeId} Highway {highwayId} Gate mutated to: {level}"
        );
    }

    private static void OnGateOverridesCleared(ushort nodeId, void* context)
    {
        Console.WriteLine($"\n[ACTUATION] Node {nodeId} Highway Overrides Cleared.");
    }
}
