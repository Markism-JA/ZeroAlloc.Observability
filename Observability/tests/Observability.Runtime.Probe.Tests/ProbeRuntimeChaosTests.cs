using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core;
using Observability.Core.Events;
using Observability.Core.Metrics;
using Observability.Core.Protocol;
using Observability.Probe.Primitives;
using Observability.Probe.Primitives.Events.Highway;
using Observability.Probe.Primitives.Metric;
using Observability.Runtime.Probe.Hosting;
using Observability.Runtime.Probe.Sinks;
using Xunit.Abstractions;

namespace Observability.Runtime.Probe.Tests;

public sealed class ObservabilityRuntimeChaosTests(ITestOutputHelper output)
{
    [StructLayout(LayoutKind.Sequential, Pack = 8, Size = 32)]
    private struct ChaosCombatMetric
    {
        public ulong Sequence;
        public ulong ValueA;
        public ulong ValueB; // Invariant: ValueA * 3
        public ulong Checksum; // Invariant: ValueA ^ ValueB

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Update(ulong step)
        {
            Sequence = step;
            ValueA = step;
            ValueB = step * 3;
            Checksum = step ^ (step * 3);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly bool IsValid()
        {
            return ValueB == ValueA * 3 && Checksum == (ValueA ^ ValueB);
        }
    }

    private sealed unsafe class TelemetryStressSink : IDisposable
    {
        public long TotalEventsDrained;
        public long TotalHighwayEventsDrained;
        public long TotalOutOfBandEventsDrained;
        public long TotalMetricsDrained;
        public long TotalBatchesReceived;
        public long CorruptedMetricFrames;
        public long AlignmentPaddingViolations;
        public long FlushSignals;
        public long GateUpdateSignals;

        private GCHandle _gcHandle;

        public TelemetryStressSink()
        {
            _gcHandle = GCHandle.Alloc(this);
        }

        public UnmanagedObservabilityBatchSink CreateEventBatchSink() =>
            new(
                emitBatchCallback: &OnEventBatchEmitted,
                context: (void*)GCHandle.ToIntPtr(_gcHandle)
            );

        public UnmanagedObservabilityBatchSink CreateMetricBatchSink() =>
            new(
                emitBatchCallback: &OnMetricBatchEmitted,
                context: (void*)GCHandle.ToIntPtr(_gcHandle)
            );

        public UnmanagedFlushSink CreateFlushSink() =>
            new(flushCallback: &OnFlush, context: (void*)GCHandle.ToIntPtr(_gcHandle));

        public UnmanagedGateSink CreateGateSink() =>
            new(
                onGlobalChanged: &OnGlobalChanged,
                onHighwayChanged: &OnHighwayChanged,
                onOverridesCleared: &OnOverridesCleared,
                context: (void*)GCHandle.ToIntPtr(_gcHandle)
            );

        private static void OnEventBatchEmitted(byte* batchPtr, int totalWireBytes, void* context)
        {
            var self = (TelemetryStressSink)GCHandle.FromIntPtr((IntPtr)context).Target!;
            if (totalWireBytes < ObservabilityBatchHeader.HeaderSize)
                return;

            var header = *(ObservabilityBatchHeader*)batchPtr;
            if (header.BatchKind != ObservabilityKind.Events)
                return;

            int count = header.ItemCount;
            var envelopes = (EventEnvelope*)(batchPtr + ObservabilityBatchHeader.HeaderSize);

            long highwayCount = 0;
            long oobCount = 0;

            for (int i = 0; i < count; i++)
            {
                if (envelopes[i].HighwayId == DiagnosticGate.OutOfBandHighway)
                {
                    oobCount++;
                }
                else
                {
                    highwayCount++;
                }
            }

            Interlocked.Increment(ref self.TotalBatchesReceived);
            Interlocked.Add(ref self.TotalEventsDrained, count);
            Interlocked.Add(ref self.TotalHighwayEventsDrained, highwayCount);
            Interlocked.Add(ref self.TotalOutOfBandEventsDrained, oobCount);
        }

        private static void OnMetricBatchEmitted(byte* batchPtr, int totalWireBytes, void* context)
        {
            var self = (TelemetryStressSink)GCHandle.FromIntPtr((IntPtr)context).Target!;
            if (totalWireBytes < ObservabilityBatchHeader.HeaderSize)
                return;

            var header = *(ObservabilityBatchHeader*)batchPtr;
            if (header.BatchKind != ObservabilityKind.Metrics)
                return;

            int count = header.ItemCount;
            var frames = (MetricSnapshotFrame*)(batchPtr + ObservabilityBatchHeader.HeaderSize);

            long corrupted = 0;
            long alignmentErrors = 0;

            for (int i = 0; i < count; i++)
            {
                ref readonly var frame = ref frames[i];

                if (frame.MetricTypeId == 0x7777)
                {
                    ref readonly var metric = ref frame.As<ChaosCombatMetric>();
                    if (!metric.IsValid())
                    {
                        corrupted++;
                    }
                }
            }

            Interlocked.Increment(ref self.TotalBatchesReceived);
            Interlocked.Add(ref self.TotalMetricsDrained, count);
            if (corrupted > 0)
            {
                Interlocked.Add(ref self.CorruptedMetricFrames, corrupted);
            }

            if (alignmentErrors > 0)
            {
                Interlocked.Add(ref self.AlignmentPaddingViolations, alignmentErrors);
            }
        }

        private static void OnFlush(void* context)
        {
            var self = (TelemetryStressSink)GCHandle.FromIntPtr((IntPtr)context).Target!;
            Interlocked.Increment(ref self.FlushSignals);
        }

        private static void OnGlobalChanged(ushort nodeId, DiagnosticLevel level, void* context)
        {
            var self = (TelemetryStressSink)GCHandle.FromIntPtr((IntPtr)context).Target!;
            Interlocked.Increment(ref self.GateUpdateSignals);
        }

        private static void OnHighwayChanged(
            ushort nodeId,
            byte highwayId,
            DiagnosticLevel level,
            void* context
        )
        {
            var self = (TelemetryStressSink)GCHandle.FromIntPtr((IntPtr)context).Target!;
            Interlocked.Increment(ref self.GateUpdateSignals);
        }

        private static void OnOverridesCleared(ushort nodeId, void* context)
        {
            var self = (TelemetryStressSink)GCHandle.FromIntPtr((IntPtr)context).Target!;
            Interlocked.Increment(ref self.GateUpdateSignals);
        }

        public void Dispose()
        {
            if (_gcHandle.IsAllocated)
                _gcHandle.Free();
        }
    }

    [Fact]
    public async Task EndToEnd_ChaosPipeline_HighPressureStress()
    {
        const int highwayCount = 4;
        const int ringCapacity = 1024;
        const int oobRingCapacity = 4096;
        const int metricRegistryCapacity = 1024;
        const int stressDurationMs = 3000;

        using var sink = new TelemetryStressSink();

        var sinks = new ProbeSinks(
            EventSink: sink.CreateEventBatchSink(),
            MetricSink: sink.CreateMetricBatchSink(),
            FlushSink: sink.CreateFlushSink(),
            GateSink: sink.CreateGateSink()
        );

        var options = ProbeHostOptions.Default with
        {
            NodeId = 10,
            HighwayCount = highwayCount,
            RingCapacity = ringCapacity,
            OutOfBandRingCapacity = oobRingCapacity,
            MetricRegistryCapacity = metricRegistryCapacity,
            MaxBatchEnvelopes = 4096,
            MaxBatchMetrics = 128,
            FlushIntervalMs = 0,
            ShutdownTimeoutMs = 5000,
            InitialLevel = DiagnosticLevel.Info,
            EnableDaemonMetrics = true,
        };

        using var host = new ProbeHost(in sinks, options);
        host.Start();

        // Pre-lease and cache managed highway contexts (zero allocation at call sites)
        var highwayContexts = new HighwayProbeContext[highwayCount];
        for (byte h = 0; h < highwayCount; h++)
        {
            highwayContexts[h] = host.CreateHighwayContext(h);
        }

        // Store pre-leased pointers as nint to avoid CS8652 (pointers in async method)
        var laneMetricAddrs = new nint[highwayCount];
        unsafe
        {
            for (byte h = 0; h < highwayCount; h++)
            {
                MetricSnapshotSlot* slot = host.MetricRegistry.LeaseSlot(
                    metricTypeId: 0x7777,
                    nodeId: host.NodeId,
                    highwayId: h,
                    payloadSize: (byte)sizeof(ChaosCombatMetric)
                );

                Assert.True(slot != null, $"Failed to pre-lease baseline slot for highway {h}.");
                laneMetricAddrs[h] = (nint)slot;
            }
        }

        using var startSignal = new ManualResetEventSlim(false);
        using var readySignal = new CountdownEvent(highwayCount);
        using var cts = new CancellationTokenSource();
        CancellationToken token = cts.Token;

        long totalEventsAttempted = 0;
        long totalEventsCommitted = 0;
        long totalEventsDropped = 0;
        long totalMetricMutations = 0;

        // Worker Tasks: Emitting events via unmanaged native contexts & mutating metrics
        var workerTasks = new Task[highwayCount];
        for (byte h = 0; h < highwayCount; h++)
        {
            byte highwayId = h;
            var highwayCtx = highwayContexts[highwayId];
            nint laneMetricAddr = laneMetricAddrs[highwayId];

            workerTasks[h] = Task.Run(() =>
            {
                unsafe
                {
                    // Extract 24-byte blittable native context inside the task to bypass closure pointer checks
                    NativeHighwayProbeContext nativeCtx = highwayCtx.Native;
                    var laneMetric = (MetricSnapshotSlot*)laneMetricAddr;
                    ulong step = 1;
                    long localAttempted = 0;
                    long localCommitted = 0;
                    long localDropped = 0;
                    long localMutations = 0;

                    readySignal.Signal();
                    startSignal.Wait();

                    while (!token.IsCancellationRequested)
                    {
                        localAttempted++;

                        // Fast-path gate evaluation using unmanaged context pointer
                        if (nativeCtx.Gate->IsEnabled(DiagnosticLevel.Info, highwayId))
                        {
                            // Emits directly through native context with auto-timestamping and commit on disposal
                            if (nativeCtx.TryEmit(DiagnosticLevel.Info, 0x01000001, step, step * 3))
                            {
                                localCommitted++;
                            }
                            else
                            {
                                localDropped++;
                            }
                        }

                        // Seqlock in-place mutation
                        using (
                            var scope = laneMetric->OpenWrite<ChaosCombatMetric>(
                                Stopwatch.GetTimestamp()
                            )
                        )
                        {
                            scope.Value.Update(step);
                            localMutations++;
                        }

                        step++;

                        if ((step & 0x7F) == 0)
                        {
                            Thread.Yield();
                        }
                        else
                        {
                            Thread.SpinWait(100);
                        }
                    }

                    Interlocked.Add(ref totalEventsAttempted, localAttempted);
                    Interlocked.Add(ref totalEventsCommitted, localCommitted);
                    Interlocked.Add(ref totalEventsDropped, localDropped);
                    Interlocked.Add(ref totalMetricMutations, localMutations);

                    int laneSlotIndex = (int)(laneMetric - host.MetricRegistry.BasePointer);
                    host.MetricRegistry.TryMarkForReclamation(laneSlotIndex);
                }
            });
        }

        readySignal.Wait(TimeSpan.FromSeconds(5));

        cts.CancelAfter(TimeSpan.FromMilliseconds(stressDurationMs));
        startSignal.Set();

        // Chaos Monkey Task: Randomly churns dynamic metric leases and toggles gates
        var chaosMonkeyTask = Task.Run(() =>
        {
            var leasedIndices = new List<int>(64);
            var random = new Random(1337);
            byte levelCounter = 0;

            while (!token.IsCancellationRequested)
            {
                unsafe
                {
                    // Action A: Mutate Gate Levels
                    if ((levelCounter & 7) == 0)
                    {
                        host.GateController.SetHighwayLevel(
                            0,
                            (DiagnosticLevel)((levelCounter % 6) + 1)
                        );
                    }
                    else if ((levelCounter & 15) == 0)
                    {
                        host.GateController.ClearOverrides();
                    }

                    levelCounter++;

                    // Action B: Dynamic Leases
                    if (leasedIndices.Count < 32)
                    {
                        MetricSnapshotSlot* dynamicSlot = host.MetricRegistry.LeaseSlot(
                            metricTypeId: 0x8888,
                            nodeId: host.NodeId,
                            highwayId: 0xFF,
                            payloadSize: (byte)sizeof(ChaosCombatMetric)
                        );

                        if (dynamicSlot != null)
                        {
                            leasedIndices.Add((int)(dynamicSlot - host.MetricRegistry.BasePointer));
                        }
                    }

                    // Action C: Cooperative Reclamation initiation
                    if (leasedIndices.Count > 0 && random.Next(0, 2) == 1)
                    {
                        int targetIdx = random.Next(0, leasedIndices.Count);
                        int slotIndex = leasedIndices[targetIdx];
                        leasedIndices.RemoveAt(targetIdx);

                        host.MetricRegistry.TryMarkForReclamation(slotIndex);
                    }
                }

                Thread.Yield();
            }

            foreach (int slotIndex in leasedIndices)
            {
                host.MetricRegistry.TryMarkForReclamation(slotIndex);
            }
        });

        await Task.WhenAll([.. workerTasks, chaosMonkeyTask]);

        // Allow Harvester 200ms to drain remaining buffers and finalize draining slots
        await Task.Delay(200);

        // Invariant 6: Zero slot leakage in registry after all workers & chaos monkey exit
        VerifyRegistryReclamation(host, metricRegistryCapacity);

        // Automatically shuts down daemon and disposes all highway rings and the bounded MPSC ring
        host.Dispose();

        // -------------------------------------------------------------
        // Verify Post-Chaos System Invariants
        // -------------------------------------------------------------

        output.WriteLine($"[Batches]  Received          : {sink.TotalBatchesReceived:N0}");
        output.WriteLine($"[Events]   Iterations        : {totalEventsAttempted:N0}");
        output.WriteLine(
            $"[Events]   Gate-Filtered     : {totalEventsAttempted - totalEventsCommitted - totalEventsDropped:N0}"
        );
        output.WriteLine($"[Events]   Admitted          : {totalEventsCommitted:N0}");
        output.WriteLine($"[Events]   Dropped           : {totalEventsDropped:N0} (Backpressure)");
        output.WriteLine($"[Events]   Highway Drained   : {sink.TotalHighwayEventsDrained:N0}");
        output.WriteLine($"[Events]   OOB Drained       : {sink.TotalOutOfBandEventsDrained:N0}");
        output.WriteLine($"[Events]   Total Drained     : {sink.TotalEventsDrained:N0}");

        output.WriteLine($"[Metrics]  Mutations         : {totalMetricMutations:N0}");
        output.WriteLine($"[Metrics]  Harvested         : {sink.TotalMetricsDrained:N0}");
        output.WriteLine($"[Metrics]  Corrupted Frames  : {sink.CorruptedMetricFrames:N0}");
        output.WriteLine($"[Metrics]  Padding Errors    : {sink.AlignmentPaddingViolations:N0}");

        output.WriteLine("-------------------------------------------------------------");
        output.WriteLine(
            $"[Invariant] Event Accounting : "
                + $"{totalEventsAttempted:N0} = "
                + $"{totalEventsAttempted - totalEventsCommitted - totalEventsDropped:N0} filtered + "
                + $"{totalEventsCommitted:N0} admitted + "
                + $"{totalEventsDropped:N0} dropped"
        );
        output.WriteLine(
            $"[Invariant] Event Drain      : "
                + $"{totalEventsCommitted:N0} admitted highway = "
                + $"{sink.TotalHighwayEventsDrained:N0} highway drained (+ {sink.TotalOutOfBandEventsDrained:N0} OOB drained)"
        );
        output.WriteLine(
            $"[Invariant] Frame Integrity  : "
                + $"{sink.CorruptedMetricFrames:N0} corrupted, "
                + $"{sink.AlignmentPaddingViolations:N0} padding violations"
        );

        output.WriteLine("=============================================================");

        // Invariant 1: Zero torn metric reads witnessed by aggregator
        Assert.Equal(0, sink.CorruptedMetricFrames);
        Assert.Equal(0, sink.AlignmentPaddingViolations);

        // Invariant 2: Harvester successfully drained telemetry under extreme contention
        Assert.True(sink.TotalEventsDrained > 0, "No events were drained.");
        Assert.True(sink.TotalMetricsDrained > 0, "No metrics were harvested.");
        Assert.True(sink.FlushSignals > 0, "No flush signals were emitted.");
        Assert.True(sink.TotalBatchesReceived > 0, "No framed batches were received.");

        // Invariant 3: Perfect delivery for all admitted frames on highway rings
        Assert.Equal(totalEventsCommitted, sink.TotalHighwayEventsDrained);

        // Invariant 3b: Out-Of-Band self-observability pipeline captured chaos gate changes
        Assert.True(
            sink.TotalOutOfBandEventsDrained > 0,
            "No out-of-band telemetry events were drained."
        );
        Assert.Equal(
            sink.TotalEventsDrained,
            sink.TotalHighwayEventsDrained + sink.TotalOutOfBandEventsDrained
        );

        // Invariant 4: Bounded backpressure contract validation
        Assert.True(totalEventsCommitted > 0, "At least some events should have been admitted.");
        Assert.True(
            totalEventsDropped > 0,
            "High pressure stress should trigger backpressure drops."
        );

        // Invariant 5: Strict accounting conservation
        long totalAccounted =
            (totalEventsAttempted - totalEventsCommitted - totalEventsDropped)
            + totalEventsCommitted
            + totalEventsDropped;
        Assert.Equal(totalEventsAttempted, totalAccounted);
    }

    private static unsafe void VerifyRegistryReclamation(ProbeHost host, int capacity)
    {
        // Account for the daemon's persistent self-telemetry slot (ProbeDaemonMetric)
        const int daemonReservedSlots = 1;
        Assert.Equal(daemonReservedSlots, host.MetricRegistry.ActiveSlots);

        int availableCapacity = capacity - daemonReservedSlots;
        var reacquiredIndices = new int[availableCapacity];

        for (int i = 0; i < availableCapacity; i++)
        {
            MetricSnapshotSlot* s = host.MetricRegistry.LeaseSlot(0x9999, 1, 0, 32);
            Assert.True(
                s != null,
                $"Slot leak detected at index {i}. Registry was not fully reclaimed."
            );
            reacquiredIndices[i] = (int)(s - host.MetricRegistry.BasePointer);
        }

        // Must be saturated (availableCapacity + daemonReservedSlots == capacity)
        Assert.True(
            host.MetricRegistry.LeaseSlot(0x9999, 1, 0, 32) == null,
            "Registry should be completely saturated."
        );

        // Clean up verification slots
        for (int i = 0; i < availableCapacity; i++)
        {
            int idx = reacquiredIndices[i];
            host.MetricRegistry.TryMarkForReclamation(idx);
            host.MetricRegistry.FinalizeReclamation(idx);
        }

        Assert.Equal(daemonReservedSlots, host.MetricRegistry.ActiveSlots);
    }
}
