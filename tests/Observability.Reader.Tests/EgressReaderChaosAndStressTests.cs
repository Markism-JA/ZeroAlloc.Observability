using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core;
using Observability.Core.Egress;
using Observability.Core.Events;
using Observability.Core.Metrics;
using Observability.Core.Protocol;
using Observability.Reader.Client;
using Observability.Reader.Discovery;
using Observability.Reader.Engine;
using Observability.Reader.Filtering;
using Observability.Runtime.Egress;
using Observability.Runtime.Egress.Hosting;
using Platform.Memory;
using Xunit.Abstractions;

namespace Observability.Reader.Tests;

[Collection("NonParallelAllocationTests")]
public sealed unsafe class EgressReaderChaosAndStressTests(ITestOutputHelper output)
{
    [StructLayout(LayoutKind.Sequential, Pack = 8, Size = 32)]
    private struct ChaosCombatMetric
    {
        public ulong Sequence;
        public ulong ValueA;
        public ulong ValueB;
        public ulong Checksum;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Update(ulong step)
        {
            Sequence = step;
            ValueA = step;
            ValueB = step * 3;
            Checksum = step ^ (step * 3);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly bool IsValid() => ValueB == (ValueA * 3) && Checksum == (ValueA ^ ValueB);
    }

    // =========================================================================
    // CHAOS TEST 1: Multi-Node Convergence Storm Under Full Saturating Ingress
    // =========================================================================

    [Fact]
    public void Chaos_MultiNodeClusterStorm_EnforcesTornFreeReadsAndMonotonicOrdering()
    {
        const int nodeCount = 3;
        const int testDurationMs = 3000;
        const string prefix = "chaos_storm_cluster";

        var nodes = new EgressBootstrapper[nodeCount];
        ushort[] nodeIds = [201, 202, 203];

        for (int i = 0; i < nodeCount; i++)
        {
            ushort nodeId = nodeIds[i];
            NativeMemoryMap.UnlinkShared($"{prefix}_{nodeId}");

            var hostOpts = EgressHostOptions.Default with
            {
                NodeId = nodeId,
                SegmentName = $"{prefix}_{nodeId}",
                InboundPortCount = 2, // Port 0: Events, Port 1: Metrics
                InboundRingCapacity = 8192,
                // FlushIntervalMs = 0 ensures immediate SHM commit, eliminating inter-daemon timer skew
                FlushIntervalMs = 0,
                TelemetryEventCapacity = 32768,
                DaemonEventCapacity = 256,
            };
            nodes[i] = EgressBootstrapper.Boot(hostOpts);
        }

        var discoveryOpts = new ClusterDiscoveryOptions
        {
            SegmentPrefix = prefix,
            ExpectedMagic = MemDefaults.DefaultExpectedMagic,
            ExpectedAbiVersion = MemDefaults.DefaultExpectedAbiVersion,
            MaxDiscoveredNodes = 8,
            StaleThresholdSeconds = 5,
            DeadThresholdSeconds = 10,
        };

        using var session = new ClusterReaderSession(in discoveryOpts);

        Span<NodeTransition> transitions = stackalloc NodeTransition[8];
        int discovered = session.PollTopology(transitions);
        Assert.Equal(nodeCount, discovered);

        // poolPerLane MUST exceed InboundRingCapacity (8192) to eliminate pointer aliasing
        const int poolPerLane = 16384;
        int eventBatchBytes = ObservabilityBatchHeader.HeaderSize + sizeof(EventEnvelope);
        int metricBatchBytes = ObservabilityBatchHeader.HeaderSize + sizeof(MetricSnapshotFrame);
        int maxBatchBytes = Math.Max(eventBatchBytes, metricBatchBytes);

        nuint poolTotalBytes = (nuint)(nodeCount * 2 * poolPerLane * maxBatchBytes);
        byte* memoryPool = (byte*)NativeMemory.AlignedAlloc(poolTotalBytes, 64);
        NativeMemory.Clear(memoryPool, poolTotalBytes);

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(testDurationMs));
        var token = cts.Token;

        using var startSignal = new ManualResetEventSlim(false);
        using var readySignal = new CountdownEvent((nodeCount * 2) + 2);

        long totalEventsPushed = 0;
        long totalMetricsPushed = 0;
        long totalMergedEventsRead = 0;
        long totalDroppedEvents = 0;
        long totalMetricsSwept = 0;
        long tornMetricsDetected = 0;
        long intraBatchOrderingViolations = 0;

        var threads = new Thread[(nodeCount * 2) + 2];

        try
        {
            // Dedicated Event Producers (Port 0 per Node)
            for (int n = 0; n < nodeCount; n++)
            {
                int nodeIdx = n;
                ushort targetNodeId = nodeIds[n];
                var sink = nodes[nodeIdx].AcquireIngestSink(0);
                byte* laneBase = memoryPool + ((nodeIdx * 2) * poolPerLane * maxBatchBytes);

                threads[nodeIdx * 2] = new Thread(() =>
                {
                    readySignal.Signal();
                    startSignal.Wait();

                    ulong seq = 1;
                    long localEvents = 0;

                    while (!token.IsCancellationRequested)
                    {
                        byte* buf = laneBase + ((seq & (poolPerLane - 1)) * (ulong)maxBatchBytes);
                        *(ObservabilityBatchHeader*)buf = new ObservabilityBatchHeader(
                            ObservabilityKind.Events,
                            1
                        );
                        var env = (EventEnvelope*)(buf + ObservabilityBatchHeader.HeaderSize);

                        *env = new EventEnvelope(
                            timestampNs: Stopwatch.GetTimestamp(),
                            templateId: 0x1001,
                            nodeId: targetNodeId,
                            highwayId: 0,
                            level: (byte)DiagnosticLevel.Info,
                            arg0: seq,
                            arg1: seq * 3
                        );

                        if (sink.Enqueue(buf, eventBatchBytes, EgressRouteMask.All))
                        {
                            localEvents++;
                            seq++;
                            // Calibrated spin-wait prevents saturating SMT threads and keeps ring un-lapped
                            Thread.SpinWait(60);
                        }
                        else
                        {
                            Thread.SpinWait(10);
                        }
                    }

                    Interlocked.Add(ref totalEventsPushed, localEvents);
                })
                {
                    IsBackground = true,
                };

                threads[nodeIdx * 2].Start();
            }

            // Dedicated Metric Producers (Port 1 per Node)
            for (int n = 0; n < nodeCount; n++)
            {
                int nodeIdx = n;
                var sink = nodes[nodeIdx].AcquireIngestSink(1);
                byte* laneBase = memoryPool + (((nodeIdx * 2) + 1) * poolPerLane * maxBatchBytes);

                threads[(nodeIdx * 2) + 1] = new Thread(() =>
                {
                    readySignal.Signal();
                    startSignal.Wait();

                    ulong step = 1;
                    long localMetrics = 0;

                    while (!token.IsCancellationRequested)
                    {
                        byte* buf = laneBase + ((step & (poolPerLane - 1)) * (ulong)maxBatchBytes);
                        *(ObservabilityBatchHeader*)buf = new ObservabilityBatchHeader(
                            ObservabilityKind.Metrics,
                            1
                        );
                        var frame = (MetricSnapshotFrame*)(
                            buf + ObservabilityBatchHeader.HeaderSize
                        );

                        frame->TimestampNs = Stopwatch.GetTimestamp();
                        frame->MetricTypeId = (ushort)(0x100 + (step & 0x0F));
                        frame->HighwayId = 1;
                        frame->PayloadSize = (byte)sizeof(ChaosCombatMetric);

                        var metric = (ChaosCombatMetric*)frame->GetPayloadPtr();
                        metric->Update(step);

                        if (sink.Enqueue(buf, metricBatchBytes, EgressRouteMask.All))
                        {
                            localMetrics++;
                            step++;
                            Thread.SpinWait(60);
                        }
                        else
                        {
                            Thread.SpinWait(10);
                        }
                    }

                    Interlocked.Add(ref totalMetricsPushed, localMetrics);
                })
                {
                    IsBackground = true,
                };

                threads[(nodeIdx * 2) + 1].Start();
            }

            // Reader Thread A: Chronological Event Multiplexer Sweep
            int readerAIdx = nodeCount * 2;
            threads[readerAIdx] = new Thread(() =>
            {
                readySignal.Signal();
                startSignal.Wait();

                // 256-slot batch cuts per-call heap re-prime overhead
                Span<EventEnvelope> batch = stackalloc EventEnvelope[256];
                var tier1 = EventFilterDescriptor.CreateDefault();
                var tier2 = new EventSemanticGrepDescriptor();

                long localRead = 0;
                long localViolations = 0;
                long localDropped = 0;

                while (!token.IsCancellationRequested)
                {
                    int count = session.ReadMergedEvents(
                        batch,
                        in tier1,
                        in tier2,
                        null,
                        out long dropped
                    );
                    localDropped += dropped;

                    if (count > 0)
                    {
                        long batchPrev = batch[0].TimestampNs;
                        for (int i = 1; i < count; i++)
                        {
                            long cur = batch[i].TimestampNs;
                            if (cur < batchPrev)
                            {
                                localViolations++;
                            }
                            batchPrev = cur;
                        }

                        localRead += count;
                    }
                    else
                    {
                        Thread.SpinWait(10);
                    }
                }

                Interlocked.Add(ref totalMergedEventsRead, localRead);
                Interlocked.Add(ref totalDroppedEvents, localDropped);
                Interlocked.Add(ref intraBatchOrderingViolations, localViolations);
            })
            {
                IsBackground = true,
                Priority = ThreadPriority.AboveNormal,
            };
            threads[readerAIdx].Start();

            // Reader Thread B: Metric Slab Mutation Sweep & Seqlock Polling
            int readerBIdx = (nodeCount * 2) + 1;
            threads[readerBIdx] = new Thread(() =>
            {
                readySignal.Signal();
                startSignal.Wait();

                Span<MetricRecord> records = stackalloc MetricRecord[64];
                var filter = MetricFilterDescriptor.CreateDefault();

                long localSwept = 0;
                long localTorn = 0;

                while (!token.IsCancellationRequested)
                {
                    int swept = session.SweepMutatedMetrics(records, in filter);
                    for (int i = 0; i < swept; i++)
                    {
                        var metric = (ChaosCombatMetric*)records[i].Frame.GetPayloadPtr();
                        if (!metric->IsValid())
                        {
                            localTorn++;
                        }
                    }

                    localSwept += swept;

                    for (int n = 0; n < nodeCount; n++)
                    {
                        session.TrySampleDaemonMetrics(nodeIds[n], out _);
                    }

                    if (swept == 0)
                        Thread.SpinWait(10);
                }

                Interlocked.Add(ref totalMetricsSwept, localSwept);
                Interlocked.Add(ref tornMetricsDetected, localTorn);
            })
            {
                IsBackground = true,
                Priority = ThreadPriority.AboveNormal,
            };
            threads[readerBIdx].Start();

            readySignal.Wait();
            startSignal.Set();

            for (int i = 0; i < threads.Length; i++)
            {
                threads[i].Join();
            }

            output.WriteLine(
                $"[Cluster Storm] Pushed Events: {totalEventsPushed:N0} | Pushed Metrics: {totalMetricsPushed:N0}"
            );
            output.WriteLine(
                $"[Cluster Storm] Read Merged Events: {totalMergedEventsRead:N0} (Dropped: {totalDroppedEvents:N0})"
            );
            output.WriteLine(
                $"[Cluster Storm] Intra-batch Ordering Violations: {intraBatchOrderingViolations}"
            );
            output.WriteLine(
                $"[Cluster Storm] Swept Mutated Metrics: {totalMetricsSwept:N0} (Torn Reads: {tornMetricsDetected})"
            );

            Assert.Equal(0, tornMetricsDetected);
            Assert.Equal(0, intraBatchOrderingViolations);
            Assert.True(
                totalMergedEventsRead > 50_000,
                "Reader failed to acquire sufficient merged volume."
            );
            Assert.True(
                totalMetricsSwept > 1_000,
                "Reader failed to sweep sufficient mutated metrics."
            );
        }
        finally
        {
            for (int i = 0; i < nodeCount; i++)
            {
                nodes[i]?.Dispose();
                NativeMemoryMap.UnlinkShared($"{prefix}_{nodeIds[i]}");
            }

            NativeMemory.AlignedFree(memoryPool);
        }
    }

    // =========================================================================
    // CHAOS TEST 2: Node Crash-Looping & Generation Churn Under Active Reads
    // =========================================================================

    [Fact]
    public void Chaos_NodeCrashLooping_ReaderNeverCrashesAndReanchorsTopologyCleanly()
    {
        const string prefix = "chaos_reboot_test";
        const ushort stableNodeId = 301;
        const ushort volatileNodeId = 302;
        const int testDurationMs = 2500;

        NativeMemoryMap.UnlinkShared($"{prefix}_{stableNodeId}");
        NativeMemoryMap.UnlinkShared($"{prefix}_{volatileNodeId}");

        var stableOpts = EgressHostOptions.Default with
        {
            NodeId = stableNodeId,
            SegmentName = $"{prefix}_{stableNodeId}",
            InboundPortCount = 1,
            InboundRingCapacity = 2048,
            TelemetryEventCapacity = 4096,
        };
        using var stableNode = EgressBootstrapper.Boot(stableOpts);

        var discoveryOpts = new ClusterDiscoveryOptions
        {
            SegmentPrefix = prefix,
            ExpectedMagic = MemDefaults.DefaultExpectedMagic,
            ExpectedAbiVersion = MemDefaults.DefaultExpectedAbiVersion,
            MaxDiscoveredNodes = 4,
            StaleThresholdSeconds = 1,
            DeadThresholdSeconds = 2,
            AutoDetachDeadNodes = true,
        };

        using var session = new ClusterReaderSession(in discoveryOpts);

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(testDurationMs));
        var token = cts.Token;

        using var startSignal = new ManualResetEventSlim(false);
        using var readySignal = new CountdownEvent(3);

        long rebootsInduced = 0;
        long totalReads = 0;

        var readerThread = new Thread(() =>
        {
            readySignal.Signal();
            startSignal.Wait();

            Span<NodeTransition> transitions = stackalloc NodeTransition[4];
            Span<EventEnvelope> batch = stackalloc EventEnvelope[32];
            var tier1 = EventFilterDescriptor.CreateDefault();
            var tier2 = new EventSemanticGrepDescriptor();

            while (!token.IsCancellationRequested)
            {
                session.PollTopology(transitions);
                int live = session.ReadMergedEvents(batch, in tier1, in tier2, null, out _);
                int hist = session.QueryClusterHistory(batch, in tier1, in tier2, null);

                Interlocked.Add(ref totalReads, live + hist);
                Thread.SpinWait(20);
            }
        })
        {
            IsBackground = true,
        };
        readerThread.Start();

        var stableProducer = new Thread(() =>
        {
            readySignal.Signal();
            startSignal.Wait();

            var sink = stableNode.AcquireIngestSink(0);
            const int poolSize = 1024;
            int batchBytes = ObservabilityBatchHeader.HeaderSize + sizeof(EventEnvelope);
            byte* pool = (byte*)NativeMemory.AlignedAlloc((nuint)(poolSize * batchBytes), 64);

            try
            {
                ulong seq = 1;
                while (!token.IsCancellationRequested)
                {
                    byte* buf = pool + ((seq & (poolSize - 1)) * (ulong)batchBytes);
                    *(ObservabilityBatchHeader*)buf = new ObservabilityBatchHeader(
                        ObservabilityKind.Events,
                        1
                    );
                    var env = (EventEnvelope*)(buf + ObservabilityBatchHeader.HeaderSize);
                    *env = new EventEnvelope(
                        Stopwatch.GetTimestamp(),
                        1,
                        stableNodeId,
                        0,
                        0,
                        seq,
                        0
                    );

                    sink.Enqueue(buf, batchBytes, EgressRouteMask.All);
                    seq++;
                    Thread.SpinWait(50);
                }
            }
            finally
            {
                NativeMemory.AlignedFree(pool);
            }
        })
        {
            IsBackground = true,
        };
        stableProducer.Start();

        var flapperThread = new Thread(() =>
        {
            readySignal.Signal();
            startSignal.Wait();

            var volatileOpts = EgressHostOptions.Default with
            {
                NodeId = volatileNodeId,
                SegmentName = $"{prefix}_{volatileNodeId}",
                InboundPortCount = 1,
                InboundRingCapacity = 2048,
                TelemetryEventCapacity = 4096,
            };

            const int poolSize = 256;
            int batchBytes = ObservabilityBatchHeader.HeaderSize + sizeof(EventEnvelope);
            byte* flapperPool = (byte*)
                NativeMemory.AlignedAlloc((nuint)(poolSize * batchBytes), 64);

            try
            {
                while (!token.IsCancellationRequested)
                {
                    EgressBootstrapper? volatileNode = null;
                    try
                    {
                        volatileNode = EgressBootstrapper.Boot(volatileOpts);
                        var sink = volatileNode.AcquireIngestSink(0);

                        for (ulong i = 0; i < 30; i++)
                        {
                            byte* buf = flapperPool + ((i & (poolSize - 1)) * (ulong)batchBytes);
                            *(ObservabilityBatchHeader*)buf = new ObservabilityBatchHeader(
                                ObservabilityKind.Events,
                                1
                            );
                            var env = (EventEnvelope*)(buf + ObservabilityBatchHeader.HeaderSize);
                            *env = new EventEnvelope(
                                Stopwatch.GetTimestamp(),
                                2,
                                volatileNodeId,
                                0,
                                0,
                                i,
                                0
                            );

                            sink.Enqueue(buf, batchBytes, EgressRouteMask.All);
                        }

                        Thread.Sleep(20);
                    }
                    finally
                    {
                        // Clean host shutdown: unmaps without unlinking so no 0-byte race occurs
                        volatileNode?.Dispose();
                        Interlocked.Increment(ref rebootsInduced);
                    }

                    Thread.Sleep(15);
                }
            }
            finally
            {
                NativeMemory.AlignedFree(flapperPool);
            }
        })
        {
            IsBackground = true,
        };
        flapperThread.Start();

        readySignal.Wait();
        startSignal.Set();

        readerThread.Join();
        stableProducer.Join();
        flapperThread.Join();

        output.WriteLine(
            $"[CrashLoop] Node reboots survived: {rebootsInduced:N0} | Reader operations: {totalReads:N0}"
        );

        Assert.True(rebootsInduced > 3, "Chaos thread did not execute sufficient reboots.");
        Assert.True(session.IsNodeActive(stableNodeId), "Stable node was evicted unintentionally.");

        NativeMemoryMap.UnlinkShared($"{prefix}_{stableNodeId}");
        NativeMemoryMap.UnlinkShared($"{prefix}_{volatileNodeId}");
    }

    // =========================================================================
    // CHAOS TEST 3: Extreme Ring Buffer Overrun & Lap Detection
    // =========================================================================

    [Fact]
    public void Chaos_CircularWindowLapDetection_DrainsCleanlyWithoutCorruptedSequences()
    {
        const int capacity = 128;
        const int totalEvents = 16384;
        const ushort nodeId = 401;
        const string prefix = "chaos_lap_test";

        NativeMemoryMap.UnlinkShared($"{prefix}_{nodeId}");

        var hostOpts = EgressHostOptions.Default with
        {
            NodeId = nodeId,
            SegmentName = $"{prefix}_{nodeId}",
            InboundPortCount = 1,
            InboundRingCapacity = 1024,
            TelemetryEventCapacity = capacity,
        };

        using var bootstrapper = EgressBootstrapper.Boot(hostOpts);

        var discoveryOpts = new ClusterDiscoveryOptions
        {
            SegmentPrefix = prefix,
            MaxDiscoveredNodes = 2,
        };
        using var session = new ClusterReaderSession(in discoveryOpts);

        Span<NodeTransition> trans = stackalloc NodeTransition[2];
        session.PollTopology(trans);

        var sink = bootstrapper.AcquireIngestSink(0);
        int batchBytes = ObservabilityBatchHeader.HeaderSize + sizeof(EventEnvelope);

        // Pre-allocate buffer ring matching inbound capacity to prevent concurrent pointer mutation
        const int poolSize = 1024;
        byte* pool = (byte*)NativeMemory.AlignedAlloc((nuint)(poolSize * batchBytes), 64);

        try
        {
            for (ulong i = 1; i <= totalEvents; i++)
            {
                byte* cur = pool + ((i & (poolSize - 1)) * (ulong)batchBytes);
                *(ObservabilityBatchHeader*)cur = new ObservabilityBatchHeader(
                    ObservabilityKind.Events,
                    1
                );
                var env = (EventEnvelope*)(cur + ObservabilityBatchHeader.HeaderSize);

                *env = new EventEnvelope(
                    timestampNs: (long)(i * 10),
                    templateId: 1,
                    nodeId: nodeId,
                    highwayId: 0,
                    level: 0,
                    arg0: i,
                    arg1: i ^ 0xDEADBEEF
                );

                while (!sink.Enqueue(cur, batchBytes, EgressRouteMask.All))
                {
                    Thread.SpinWait(5);
                }
            }

            // Quiesce daemon worker so all items are written into the shared memory circular window
            Thread.Sleep(50);

            Span<EventEnvelope> drain = stackalloc EventEnvelope[capacity];
            var tier1 = EventFilterDescriptor.CreateDefault();
            var tier2 = new EventSemanticGrepDescriptor();

            int read = session.ReadMergedEvents(
                drain,
                in tier1,
                in tier2,
                null,
                out long droppedFrames
            );

            output.WriteLine(
                $"[Lap Detection] Capacity: {capacity} | Read: {read} | Dropped Frames: {droppedFrames:N0}"
            );

            Assert.Equal(totalEvents - capacity, droppedFrames);
            Assert.Equal(capacity, read);

            long prevTimestamp = 0;
            for (int i = 0; i < read; i++)
            {
                Assert.True(
                    drain[i].TimestampNs > prevTimestamp,
                    "Sequence non-monotonic after overrun recovery."
                );
                Assert.Equal(drain[i].Arg0 ^ 0xDEADBEEF, drain[i].Arg1);
                prevTimestamp = drain[i].TimestampNs;
            }
        }
        finally
        {
            NativeMemory.AlignedFree(pool);
            NativeMemoryMap.UnlinkShared($"{prefix}_{nodeId}");
        }
    }

    // =========================================================================
    // EXTREME LOAD TEST: Reader Hot-Path Zero GC Allocations Under Live Ingress
    // =========================================================================

    private struct ReaderAllocationContext
    {
        public ClusterReaderSession Session;
        public EventFilterDescriptor Tier1;
        public EventSemanticGrepDescriptor Tier2;
        public MetricFilterDescriptor MetricFilter;
    }

    [Fact]
    public void ExtremeLoad_ReaderHotPaths_ZeroGCAllocationsUnderConcurrentTraffic()
    {
        const ushort nodeId = 501;
        const string prefix = "chaos_zero_alloc";

        NativeMemoryMap.UnlinkShared($"{prefix}_{nodeId}");

        var hostOpts = EgressHostOptions.Default with
        {
            NodeId = nodeId,
            SegmentName = $"{prefix}_{nodeId}",
            InboundPortCount = 1,
            InboundRingCapacity = 4096,
            TelemetryEventCapacity = 8192,
        };

        using var bootstrapper = EgressBootstrapper.Boot(hostOpts);

        var discoveryOpts = new ClusterDiscoveryOptions
        {
            SegmentPrefix = prefix,
            MaxDiscoveredNodes = 2,
        };
        using var session = new ClusterReaderSession(in discoveryOpts);

        Span<NodeTransition> trans = stackalloc NodeTransition[2];
        session.PollTopology(trans);

        using var cts = new CancellationTokenSource();
        var token = cts.Token;

        const int poolSize = 1024;
        int batchBytes = ObservabilityBatchHeader.HeaderSize + sizeof(EventEnvelope);
        byte* pool = (byte*)NativeMemory.AlignedAlloc((nuint)(poolSize * batchBytes), 64);

        var producerTask = Task.Run(() =>
        {
            var sink = bootstrapper.AcquireIngestSink(0);
            ulong step = 1;

            while (!token.IsCancellationRequested)
            {
                byte* buf = pool + ((step & (poolSize - 1)) * (ulong)batchBytes);
                *(ObservabilityBatchHeader*)buf = new ObservabilityBatchHeader(
                    ObservabilityKind.Events,
                    1
                );
                var pEnv = (EventEnvelope*)(buf + ObservabilityBatchHeader.HeaderSize);

                *pEnv = new EventEnvelope((long)step, 1, nodeId, 0, 0, step, 0);
                sink.Enqueue(buf, batchBytes, EgressRouteMask.All);
                step++;
                Thread.SpinWait(20);
            }
        });

        Thread.Sleep(30);

        var ctx = new ReaderAllocationContext
        {
            Session = session,
            Tier1 = EventFilterDescriptor.CreateDefault(),
            Tier2 = new EventSemanticGrepDescriptor(),
            MetricFilter = MetricFilterDescriptor.CreateDefault(),
        };

        try
        {
            AllocationAssert.AssertZeroAlloc(
                ref ctx,
                static (ref ReaderAllocationContext c) =>
                {
                    Span<EventEnvelope> eventBatch = stackalloc EventEnvelope[32];
                    Span<MetricRecord> metricBatch = stackalloc MetricRecord[32];

                    c.Session.ReadMergedEvents(eventBatch, in c.Tier1, in c.Tier2, null, out _);
                    c.Session.QueryClusterHistory(eventBatch, in c.Tier1, in c.Tier2, null);
                    c.Session.SweepMutatedMetrics(metricBatch, in c.MetricFilter);
                    c.Session.TrySampleDaemonMetrics(501, out _);
                },
                warmupIterations: 200,
                testIterations: 100
            );
        }
        finally
        {
            cts.Cancel();
            producerTask.Wait();
            NativeMemory.AlignedFree(pool);
            NativeMemoryMap.UnlinkShared($"{prefix}_{nodeId}");
        }
    }
}
