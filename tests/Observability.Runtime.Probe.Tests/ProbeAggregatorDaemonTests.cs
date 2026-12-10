using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Memory.Collections.BoundedMpsc;
using Memory.Collections.Spsc;
using Observability.Core;
using Observability.Core.Events;
using Observability.Core.Metrics;
using Observability.Core.Protocol;
using Observability.Probe.Primitives;
using Observability.Probe.Primitives.Events.OutOfBand;
using Observability.Probe.Primitives.Metric;
using Observability.Runtime.Probe.Daemon;
using Observability.Runtime.Probe.Hosting;
using Observability.Runtime.Probe.Sinks;
using ProbeDaemonMetric = Observability.Probe.Primitives.ProbeDaemonMetric;

// ReSharper disable NullableWarningSuppressionIsUsed

namespace Observability.Runtime.Probe.Tests;

public sealed class ProbeAggregatorDaemonTests
{
    private const nuint _cacheLineSize = 64;
    private const int _defaultRingCapacity = 256;

    [StructLayout(LayoutKind.Sequential, Pack = 1, Size = 32)]
    private struct TestMetricPayload
    {
        public ulong ValueA;
        public ulong ValueB;
        public ulong ValueC;
        public ulong ValueD;
    }

    private sealed unsafe class TestTelemetryCollector : IDisposable
    {
        private readonly List<EventEnvelope> _capturedEvents = [];
        private readonly List<MetricSnapshotFrame> _capturedMetrics = [];
        private readonly List<ObservabilityBatchHeader> _capturedBatchHeaders = [];
        public int FlushCount;

        public readonly Lock SyncRoot = new();
        private GCHandle _gcHandle;

        public TestTelemetryCollector()
        {
            _gcHandle = GCHandle.Alloc(this);
        }

        public UnmanagedObservabilityBatchSink CreateEventBatchSink()
        {
            return new UnmanagedObservabilityBatchSink(
                emitBatchCallback: &OnEventBatchEmitted,
                context: (void*)GCHandle.ToIntPtr(_gcHandle)
            );
        }

        public UnmanagedObservabilityBatchSink CreateMetricBatchSink()
        {
            return new UnmanagedObservabilityBatchSink(
                emitBatchCallback: &OnMetricBatchEmitted,
                context: (void*)GCHandle.ToIntPtr(_gcHandle)
            );
        }

        public UnmanagedFlushSink CreateFlushSink()
        {
            return new UnmanagedFlushSink(
                flushCallback: &OnFlush,
                context: (void*)GCHandle.ToIntPtr(_gcHandle)
            );
        }

        public int EventCount
        {
            get
            {
                lock (SyncRoot)
                {
                    return _capturedEvents.Count;
                }
            }
        }

        public int MetricCount
        {
            get
            {
                lock (SyncRoot)
                {
                    return _capturedMetrics.Count;
                }
            }
        }

        public List<EventEnvelope> GetEventsSnapshot()
        {
            lock (SyncRoot)
            {
                return [.. _capturedEvents];
            }
        }

        public List<MetricSnapshotFrame> GetMetricsSnapshot()
        {
            lock (SyncRoot)
            {
                return [.. _capturedMetrics];
            }
        }

        public List<ObservabilityBatchHeader> GetBatchHeadersSnapshot()
        {
            lock (SyncRoot)
            {
                return [.. _capturedBatchHeaders];
            }
        }

        private static void OnEventBatchEmitted(byte* batchPtr, int totalWireBytes, void* context)
        {
            var handle = GCHandle.FromIntPtr((IntPtr)context);
            var self = (TestTelemetryCollector)handle.Target!;

            if (totalWireBytes < ObservabilityBatchHeader.HeaderSize)
                return;

            var header = *(ObservabilityBatchHeader*)batchPtr;
            Assert.Equal(ObservabilityKind.Events, header.BatchKind);

            int expectedPayloadBytes = header.ItemCount * sizeof(EventEnvelope);
            Assert.Equal(
                ObservabilityBatchHeader.HeaderSize + expectedPayloadBytes,
                totalWireBytes
            );

            var envelopes = (EventEnvelope*)(batchPtr + ObservabilityBatchHeader.HeaderSize);

            lock (self.SyncRoot)
            {
                self._capturedBatchHeaders.Add(header);
                for (int i = 0; i < header.ItemCount; i++)
                {
                    self._capturedEvents.Add(envelopes[i]);
                }
            }
        }

        private static void OnMetricBatchEmitted(byte* batchPtr, int totalWireBytes, void* context)
        {
            var handle = GCHandle.FromIntPtr((IntPtr)context);
            var self = (TestTelemetryCollector)handle.Target!;

            if (totalWireBytes < ObservabilityBatchHeader.HeaderSize)
                return;

            var header = *(ObservabilityBatchHeader*)batchPtr;
            Assert.Equal(ObservabilityKind.Metrics, header.BatchKind);

            int expectedPayloadBytes = header.ItemCount * sizeof(MetricSnapshotFrame);
            Assert.Equal(
                ObservabilityBatchHeader.HeaderSize + expectedPayloadBytes,
                totalWireBytes
            );

            var frames = (MetricSnapshotFrame*)(batchPtr + ObservabilityBatchHeader.HeaderSize);

            lock (self.SyncRoot)
            {
                self._capturedBatchHeaders.Add(header);
                for (int i = 0; i < header.ItemCount; i++)
                {
                    self._capturedMetrics.Add(frames[i]);
                }
            }
        }

        private static void OnFlush(void* context)
        {
            var handle = GCHandle.FromIntPtr((IntPtr)context);
            var self = (TestTelemetryCollector)handle.Target!;
            Interlocked.Increment(ref self.FlushCount);
        }

        public void Dispose()
        {
            if (_gcHandle.IsAllocated)
            {
                _gcHandle.Free();
            }
        }
    }

    [Fact]
    public void Registry_TypeSafeGenericLease_BindsCompileTimeMetadata()
    {
        using var registry = new LeasedMetricSlotRegistry(16);
        unsafe
        {
            MetricSnapshotSlot* slot = registry.LeaseSlot<ProbeDaemonMetric>(
                nodeId: 42,
                highwayId: 0
            );
            Assert.True(slot != null);
            Assert.Equal(ProbeDaemonMetric.MetricTypeId, slot->MetricTypeId);
            Assert.Equal(ProbeDaemonMetric.PayloadSize, (byte)slot->PayloadSize);
            Assert.Equal(42, slot->NodeId);
            Assert.Equal(0, slot->HighwayId);
            Assert.Equal((byte)MetricSlotFlags.Active, slot->Flags);
        }
    }

    [Fact]
    public async Task Daemon_DrainsMultiHighwayRings_PreservingOrderingAndMetadata()
    {
        const int highwayCount = 3;
        const int eventsPerHighway = 50;

        using var collector = new TestTelemetryCollector();
        using var registry = new LeasedMetricSlotRegistry(16);
        var oobRing = new BoundedMpscRing<EventEnvelope>(_defaultRingCapacity);
        var rings = new SpscRing<EventEnvelope>[highwayCount];
        for (int i = 0; i < highwayCount; i++)
        {
            rings[i] = new SpscRing<EventEnvelope>(_defaultRingCapacity);
        }

        IntPtr gateMemory = AllocGate();
        try
        {
            var options = ProbeHostOptions.Default with
            {
                MaxBatchEnvelopes = 128,
                MaxBatchMetrics = 64,
                FlushIntervalMs = 5,
                InitialLevel = DiagnosticLevel.Info,
            };

            var daemon = CreateDaemon(gateMemory, collector, rings, oobRing, registry, options);
            daemon.Start();

            using (daemon)
            {
                for (byte h = 0; h < highwayCount; h++)
                {
                    PopulateHighwayRing(rings[h], h, eventsPerHighway);
                }

                bool completed = await WaitForConditionAsync(
                    () => collector.EventCount >= highwayCount * eventsPerHighway,
                    TimeSpan.FromSeconds(3)
                );

                var events = collector.GetEventsSnapshot();
                var headers = collector.GetBatchHeadersSnapshot();

                Assert.True(completed, $"Collector only captured {events.Count} events.");
                Assert.Equal(highwayCount * eventsPerHighway, events.Count);
                Assert.True(Volatile.Read(ref collector.FlushCount) > 0);

                Assert.NotEmpty(headers);
                Assert.All(
                    headers,
                    h =>
                    {
                        Assert.Equal(ObservabilityKind.Events, h.BatchKind);
                        Assert.True(h.ItemCount > 0 && h.ItemCount <= options.MaxBatchEnvelopes);
                    }
                );

                for (byte h = 0; h < highwayCount; h++)
                {
                    var highwayEvents = events.FindAll(e => e.HighwayId == h);
                    Assert.Equal(eventsPerHighway, highwayEvents.Count);
                    for (int i = 0; i < eventsPerHighway; i++)
                    {
                        Assert.Equal(100u + (uint)i, highwayEvents[i].TemplateId);
                        Assert.Equal((ulong)i, highwayEvents[i].Arg0);
                        Assert.Equal((ulong)(i * 2), highwayEvents[i].Arg1);
                    }
                }
            }
        }
        finally
        {
            for (int i = 0; i < highwayCount; i++)
            {
                rings[i].Dispose();
            }
            oobRing.Dispose();
            FreeGate(gateMemory);
        }
    }

    [Fact]
    public async Task Daemon_WhenEventsExceedMaxBatch_ChunksEmissionsSafely()
    {
        const int batchSize = 32;
        const int totalEventsToSend = 100;

        using var collector = new TestTelemetryCollector();
        using var registry = new LeasedMetricSlotRegistry(16);
        var oobRing = new BoundedMpscRing<EventEnvelope>(_defaultRingCapacity);
        var rings = new SpscRing<EventEnvelope>[] { new(_defaultRingCapacity) };

        IntPtr gateMemory = AllocGate();
        try
        {
            var options = ProbeHostOptions.Default with
            {
                MaxBatchEnvelopes = batchSize,
                MaxBatchMetrics = 32,
                FlushIntervalMs = 5,
            };

            var daemon = CreateDaemon(gateMemory, collector, rings, oobRing, registry, options);
            daemon.Start();

            using (daemon)
            {
                PopulateHighwayRing(rings[0], 0, totalEventsToSend);

                bool completed = await WaitForConditionAsync(
                    () => collector.EventCount == totalEventsToSend,
                    TimeSpan.FromSeconds(3)
                );

                var events = collector.GetEventsSnapshot();
                var headers = collector.GetBatchHeadersSnapshot();

                Assert.True(completed);
                Assert.Equal(totalEventsToSend, events.Count);

                Assert.NotEmpty(headers);
                Assert.All(
                    headers,
                    h =>
                    {
                        Assert.True(
                            h.ItemCount <= batchSize,
                            $"Batch exceeded limit: {h.ItemCount} > {batchSize}"
                        );
                    }
                );
            }
        }
        finally
        {
            rings[0].Dispose();
            oobRing.Dispose();
            FreeGate(gateMemory);
        }
    }

    [Fact]
    public async Task Daemon_SweepsActiveMetricSlots_AndSkipsInactiveSlots()
    {
        using var collector = new TestTelemetryCollector();
        using var registry = new LeasedMetricSlotRegistry(16);
        var oobRing = new BoundedMpscRing<EventEnvelope>(_defaultRingCapacity);
        var rings = new SpscRing<EventEnvelope>[] { new(16) };

        IntPtr gateMemory = AllocGate();
        try
        {
            var options = ProbeHostOptions.Default with
            {
                MaxBatchEnvelopes = 32,
                MaxBatchMetrics = 32,
                FlushIntervalMs = 10,
            };

            int idx0;
            int idx2;

            unsafe
            {
                MetricSnapshotSlot* s0 = registry.LeaseSlot(
                    metricTypeId: 100u,
                    nodeId: 1,
                    highwayId: 0,
                    payloadSize: (byte)sizeof(TestMetricPayload)
                );
                MetricSnapshotSlot* s1 = registry.LeaseSlot(
                    metricTypeId: 101u,
                    nodeId: 1,
                    highwayId: 0,
                    payloadSize: (byte)sizeof(TestMetricPayload)
                );
                MetricSnapshotSlot* s2 = registry.LeaseSlot(
                    metricTypeId: 102u,
                    nodeId: 1,
                    highwayId: 0,
                    payloadSize: (byte)sizeof(TestMetricPayload)
                );

                using (var w0 = s0->OpenWrite<TestMetricPayload>(1111))
                {
                    w0.Value.ValueA = 42;
                }

                using (var w2 = s2->OpenWrite<TestMetricPayload>(2222))
                {
                    w2.Value.ValueA = 84;
                }

                idx0 = (int)(s0 - registry.BasePointer);
                int idx1 = (int)(s1 - registry.BasePointer);
                idx2 = (int)(s2 - registry.BasePointer);

                ReclaimSlot(registry, idx1);
            }

            var daemon = CreateDaemon(gateMemory, collector, rings, oobRing, registry, options);
            daemon.Start();

            using (daemon)
            {
                bool completed = await WaitForConditionAsync(
                    () => collector.MetricCount >= 2,
                    TimeSpan.FromSeconds(3)
                );

                var metrics = collector.GetMetricsSnapshot();
                var headers = collector.GetBatchHeadersSnapshot();

                Assert.True(completed, $"Expected metrics sweep, got {metrics.Count}.");

                Assert.Contains(metrics, m => m.MetricTypeId == 100u);
                Assert.Contains(metrics, m => m.MetricTypeId == 102u);
                Assert.DoesNotContain(metrics, m => m.MetricTypeId == 101u);

                var frame0 = metrics.Find(m => m.MetricTypeId == 100u);
                ref readonly var payload = ref frame0.As<TestMetricPayload>();
                Assert.Equal(42UL, payload.ValueA);

                Assert.Contains(headers, h => h.BatchKind == ObservabilityKind.Metrics);
            }

            ReclaimSlot(registry, idx0);
            ReclaimSlot(registry, idx2);
        }
        finally
        {
            rings[0].Dispose();
            oobRing.Dispose();
            FreeGate(gateMemory);
        }
    }

    [Fact]
    public async Task Daemon_SweepsDrainingSlot_EmitsFinalSnapshot_AndFinalizesReclamation()
    {
        using var collector = new TestTelemetryCollector();
        using var registry = new LeasedMetricSlotRegistry(16);
        var oobRing = new BoundedMpscRing<EventEnvelope>(_defaultRingCapacity);
        var rings = new SpscRing<EventEnvelope>[] { new(16) };

        IntPtr gateMemory = AllocGate();
        try
        {
            var options = ProbeHostOptions.Default with
            {
                MaxBatchEnvelopes = 32,
                MaxBatchMetrics = 32,
                FlushIntervalMs = 5,
            };

            nint slotAddr;
            int slotIndex;

            unsafe
            {
                MetricSnapshotSlot* s = registry.LeaseSlot(
                    metricTypeId: 300u,
                    nodeId: 2,
                    highwayId: 1,
                    payloadSize: (byte)sizeof(TestMetricPayload)
                );
                slotAddr = (nint)s;
                slotIndex = (int)(s - registry.BasePointer);

                using (var w = s->OpenWrite<TestMetricPayload>(9999))
                {
                    w.Value.ValueA = 777;
                    w.Value.ValueB = 888;
                }

                bool marked = registry.TryMarkForReclamation(slotIndex);
                Assert.True(marked);
                Assert.Equal((byte)MetricSlotFlags.Draining, s->Flags);
            }

            var daemon = CreateDaemon(gateMemory, collector, rings, oobRing, registry, options);
            daemon.Start();

            using (daemon)
            {
                bool completed = await WaitForConditionAsync(
                    () =>
                    {
                        var list = collector.GetMetricsSnapshot();
                        return list.Exists(m => m.MetricTypeId == 300u);
                    },
                    TimeSpan.FromSeconds(3)
                );

                var metrics = collector.GetMetricsSnapshot();
                Assert.True(
                    completed,
                    "Daemon did not capture terminal snapshot from draining slot."
                );

                var terminalFrame = metrics.Find(m => m.MetricTypeId == 300u);
                ref readonly var payload = ref terminalFrame.As<TestMetricPayload>();
                Assert.Equal(777UL, payload.ValueA);
                Assert.Equal(888UL, payload.ValueB);

                unsafe
                {
                    var slot = (MetricSnapshotSlot*)slotAddr;
                    Assert.Equal((byte)MetricSlotFlags.Inactive, Volatile.Read(ref slot->Flags));
                    Assert.Equal(0u, Volatile.Read(ref slot->Sequence));

                    MetricSnapshotSlot* recycled = registry.LeaseSlot(301u, 2, 1, 32);
                    Assert.Equal(slotAddr, (nint)recycled);
                    Assert.Equal((byte)MetricSlotFlags.Active, recycled->Flags);

                    ReclaimSlot(registry, (int)(recycled - registry.BasePointer));
                }
            }
        }
        finally
        {
            rings[0].Dispose();
            oobRing.Dispose();
            FreeGate(gateMemory);
        }
    }

    [Fact]
    public async Task Daemon_DrainsOutOfBandRing_WhenEmittedConcurrently()
    {
        const int oobEventsCount = 100;
        const int workerCount = 4;
        const int eventsPerWorker = oobEventsCount / workerCount;

        using var collector = new TestTelemetryCollector();
        using var registry = new LeasedMetricSlotRegistry(16);
        var oobRing = new BoundedMpscRing<EventEnvelope>(256);
        var highwayRings = new SpscRing<EventEnvelope>[] { new(64) };

        IntPtr gateMemory = AllocGate();
        try
        {
            var options = ProbeHostOptions.Default with
            {
                MaxBatchEnvelopes = 64,
                MaxBatchMetrics = 32,
                FlushIntervalMs = 5,
                InitialLevel = DiagnosticLevel.Info,
            };

            var daemon = CreateDaemon(
                gateMemory,
                collector,
                highwayRings,
                oobRing,
                registry,
                options
            );
            daemon.Start();

            using (daemon)
            {
                var workers = new Task[workerCount];
                for (int w = 0; w < workerCount; w++)
                {
                    int workerId = w;
                    workers[w] = Task.Run(() =>
                    {
                        ExecuteOobWorker(gateMemory, oobRing, workerId, eventsPerWorker);
                    });
                }

                await Task.WhenAll(workers);

                bool completed = await WaitForConditionAsync(
                    () =>
                    {
                        var list = collector.GetEventsSnapshot();
                        return list.FindAll(e =>
                                e.HighwayId == DiagnosticGate.OutOfBandHighway
                            ).Count >= oobEventsCount;
                    },
                    TimeSpan.FromSeconds(3)
                );

                var events = collector.GetEventsSnapshot();
                Assert.True(
                    completed,
                    $"Expected {oobEventsCount} OOB events, got {events.Count}."
                );

                var oobEvents = events.FindAll(e => e.HighwayId == DiagnosticGate.OutOfBandHighway);
                Assert.Equal(oobEventsCount, oobEvents.Count);
                Assert.All(
                    oobEvents,
                    ev =>
                    {
                        Assert.Equal(99, ev.NodeId);
                        Assert.Equal(DiagnosticGate.OutOfBandHighway, ev.HighwayId);
                        Assert.Equal((byte)DiagnosticLevel.Info, ev.Level);
                    }
                );
            }
        }
        finally
        {
            highwayRings[0].Dispose();
            oobRing.Dispose();
            FreeGate(gateMemory);
        }
    }

    [Fact]
    public async Task Daemon_IdleSweep_DoesNotTriggerFlush()
    {
        using var collector = new TestTelemetryCollector();
        using var registry = new LeasedMetricSlotRegistry(16);
        var oobRing = new BoundedMpscRing<EventEnvelope>(_defaultRingCapacity);
        var rings = new SpscRing<EventEnvelope>[] { new(16) };

        IntPtr gateMemory = AllocGate();
        try
        {
            var options = ProbeHostOptions.Default with
            {
                MaxBatchEnvelopes = 32,
                MaxBatchMetrics = 32,
                FlushIntervalMs = 5,
            };

            var daemon = CreateDaemon(gateMemory, collector, rings, oobRing, registry, options);
            daemon.Start();

            using (daemon)
            {
                await Task.Delay(50);

                Assert.Equal(0, Volatile.Read(ref collector.FlushCount));
                Assert.Equal(0, collector.EventCount);
                Assert.Equal(0, collector.MetricCount);
                Assert.Empty(collector.GetBatchHeadersSnapshot());
            }
        }
        finally
        {
            rings[0].Dispose();
            oobRing.Dispose();
            FreeGate(gateMemory);
        }
    }

    [Fact]
    public async Task Daemon_WhenEnableDaemonMetricsIsTrue_EmitsDaemonMetricsBatch()
    {
        using var collector = new TestTelemetryCollector();
        using var registry = new LeasedMetricSlotRegistry(16);
        var oobRing = new BoundedMpscRing<EventEnvelope>(_defaultRingCapacity);
        var rings = new SpscRing<EventEnvelope>[] { new(16) };
        IntPtr gateMemory = AllocGate();

        try
        {
            var options = ProbeHostOptions.Default with
            {
                MaxBatchEnvelopes = 32,
                MaxBatchMetrics = 32,
                FlushIntervalMs = 5,
                EnableDaemonMetrics = true,
            };

            var daemon = CreateDaemon(gateMemory, collector, rings, oobRing, registry, options);
            daemon.Start();

            using (daemon)
            {
                bool completed = await WaitForConditionAsync(
                    () =>
                        collector
                            .GetMetricsSnapshot()
                            .Exists(m => m.MetricTypeId == ProbeDaemonMetric.MetricTypeId),
                    TimeSpan.FromSeconds(2)
                );

                Assert.True(completed, "Daemon failed to emit its own ProbeDaemonMetric frame.");

                var frame = collector
                    .GetMetricsSnapshot()
                    .FindLast(m => m.MetricTypeId == ProbeDaemonMetric.MetricTypeId);
                ref readonly var metric = ref frame.As<ProbeDaemonMetric>();
                Assert.True(metric.TotalSweeps > 0);
            }
        }
        finally
        {
            rings[0].Dispose();
            oobRing.Dispose();
            FreeGate(gateMemory);
        }
    }

    // ---------------------------------------------------------------------------
    // Isolated Helpers
    // ---------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ReclaimSlot(LeasedMetricSlotRegistry registry, int slotIndex)
    {
        registry.TryMarkForReclamation(slotIndex);
        registry.FinalizeReclamation(slotIndex);
    }

    private static ProbeAggregatorDaemon CreateDaemon(
        IntPtr gateMemory,
        TestTelemetryCollector collector,
        SpscRing<EventEnvelope>[] rings,
        BoundedMpscRing<EventEnvelope> oobRing,
        LeasedMetricSlotRegistry registry,
        in ProbeHostOptions options
    )
    {
        unsafe
        {
            return new ProbeAggregatorDaemon(
                (DiagnosticGate*)gateMemory,
                collector.CreateEventBatchSink(),
                collector.CreateMetricBatchSink(),
                collector.CreateFlushSink(),
                rings,
                oobRing,
                registry,
                options
            );
        }
    }

    private static void PopulateHighwayRing(SpscRing<EventEnvelope> ring, byte highwayId, int count)
    {
        for (uint i = 0; i < count; i++)
        {
            unsafe
            {
                Assert.True(ring.TryGetWritePointer(out EventEnvelope* slot));
                *slot = new EventEnvelope(
                    timestampNs: i + 1000,
                    templateId: 100u + i,
                    nodeId: 1,
                    highwayId: highwayId,
                    level: (byte)DiagnosticLevel.Info,
                    arg0: i,
                    arg1: i * 2
                );
                ring.CommitWrite();
            }
        }
    }

    private static unsafe void ExecuteOobWorker(
        IntPtr gateMemory,
        BoundedMpscRing<EventEnvelope> oobRing,
        int workerId,
        int count
    )
    {
        var context = new OutOfBandProbeContext(
            gate: (DiagnosticGate*)gateMemory,
            nodeId: 99,
            ring: oobRing
        );

        for (int i = 0; i < count; i++)
        {
            uint templateId = (uint)(5000 + (workerId * 100) + i);
            bool emitted = context.TryEmit(
                level: DiagnosticLevel.Info,
                templateId: templateId,
                arg0: (ulong)workerId,
                arg1: (ulong)i
            );

            Assert.True(
                emitted,
                "OutOfBandProbeContext.TryEmit failed to commit frame into BoundedMpscRing."
            );
        }
    }

    private static async Task<bool> WaitForConditionAsync(Func<bool> condition, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < timeout)
        {
            if (condition())
            {
                return true;
            }
            await Task.Delay(2);
        }
        return condition();
    }

    private static IntPtr AllocGate()
    {
        unsafe
        {
            var ptr = (DiagnosticGate*)
                NativeMemory.AlignedAlloc((nuint)sizeof(DiagnosticGate), _cacheLineSize);
            NativeMemory.Clear(ptr, (nuint)sizeof(DiagnosticGate));
            ptr->SetGlobalLevel(DiagnosticLevel.Info);
            return (IntPtr)ptr;
        }
    }

    private static void FreeGate(IntPtr handle)
    {
        unsafe
        {
            NativeMemory.AlignedFree((void*)handle);
        }
    }
}
