using System.Diagnostics;
using Memory.Collections.CircularWindow;
using Observability.Core;
using Observability.Core.Egress;
using Observability.Core.Events;
using Observability.Core.Metrics;
using Observability.Core.Protocol;
using Observability.Reader.Engine;
using Observability.Runtime.Egress.Drivers;
using Observability.Runtime.Egress.Engine;
using Observability.Runtime.Egress.SharedMemory;
using Platform.Memory;
using Platform.Memory.Shared;

namespace Observability.Runtime.Egress.Tests;

public sealed unsafe class SharedMemoryStoreDriverTests
{
    private const uint EgressMagic = MemDefaults.DefaultExpectedMagic;
    private const uint EgressAbiVersion = MemDefaults.DefaultExpectedAbiVersion;

    [Fact]
    public void EgressPipeline_IngestWireBatches_WritesToSharedMemoryPartitions()
    {
        const ushort testNodeId = 77;
        const int eventCapacity = 128;
        const int daemonEventCapacity = 32;
        const string segmentName = "test_shm_store_driver_lifecycle";

        nuint eventWindowBytes =
            64 + (eventCapacity * (nuint)sizeof(CircularWindowSlot<EventEnvelope>));
        nuint daemonEventsBytes = 64 + (daemonEventCapacity * (nuint)sizeof(DaemonDiagnosticEvent));

        nuint metricSlabBytes = MetricSlabLayout.TotalSlabBytes;

        var plan = new SharedMemoryPlan()
            .AddRegion(
                SharedMemSegments.DaemonMetrics,
                (nuint)sizeof(EgressDaemonMetrics),
                alignment: 64
            )
            .AddRegion(SharedMemSegments.DaemonEvents, daemonEventsBytes, alignment: 64)
            .AddRegion(SharedMemSegments.MetricSlab, metricSlabBytes, alignment: 64)
            .AddRegion(SharedMemSegments.EventWindow, eventWindowBytes, alignment: 64);

        using var session = SharedMemorySession.OpenOrCreateShared(
            name: segmentName,
            magic: EgressMagic,
            abiVersion: EgressAbiVersion,
            nodeId: testNodeId,
            plan: plan,
            timeout: TimeSpan.FromSeconds(5),
            protection: MemoryMapProtection.ReadWrite,
            options: MemoryMapOptions.PreFault
        );

        using var registry = new EgressDriverRegistry();
        using var memDriver = new SharedMemoryStoreDriver(
            session: session,
            eventCapacity: eventCapacity,
            daemonEventCapacity: daemonEventCapacity
        );

        // Claims reserved slot 0
        memDriver.Register(registry: registry);

        const int driverSlot = 0;
        ulong routeMask = EgressRouteMask.ForDriver(driverSlot);

        Assert.True(
            (registry.ActiveMask & routeMask) != 0,
            "Driver did not set active bit for slot 0."
        );

        SharedMemoryRegion evntRegion = session.GetRegion(SharedMemSegments.EventWindow);
        SharedMemoryRegion metrRegion = session.GetRegion(SharedMemSegments.MetricSlab);

        var eventCursorPtr = (long*)evntRegion.Pointer;
        var eventSlots = (CircularWindowSlot<EventEnvelope>*)(evntRegion.Pointer + 64);

        // Fix 2: Bind to the embedded MetricRegistry and offset the DoubleBufferedSlot pointer
        byte* metrBase = metrRegion.Pointer;
        var metricRegistry = MetricRegistry.Format(metrBase);
        var metricSlots = (DoubleBufferedSlot*)(metrBase + MetricSlabLayout.RegistryBytes);

        // ---------------------------------------------------------------------
        // 1. Ingest Events
        // ---------------------------------------------------------------------
        const int eventCount = 5;
        int eventWireBytes =
            ObservabilityBatchHeader.HeaderSize + (eventCount * sizeof(EventEnvelope));
        byte* eventWireBuffer = stackalloc byte[eventWireBytes];

        *(ObservabilityBatchHeader*)eventWireBuffer = new ObservabilityBatchHeader(
            ObservabilityKind.Events,
            eventCount
        );
        var eventPayload = (EventEnvelope*)(eventWireBuffer + ObservabilityBatchHeader.HeaderSize);

        for (uint i = 0; i < eventCount; i++)
        {
            eventPayload[i] = new EventEnvelope(
                timestampNs: 1_000_000 + (long)i,
                templateId: 500 + i,
                nodeId: testNodeId,
                highwayId: 0,
                level: (byte)DiagnosticLevel.Info,
                arg0: i * 10,
                arg1: i * 20
            );
        }

        BatchDispatcher.IngestWireBatch(registry, eventWireBuffer, eventWireBytes);

        // Verify write cursor advanced in shared memory
        long cursor = Volatile.Read(ref *eventCursorPtr);
        Assert.Equal(eventCount, cursor);

        // Verify slot contents directly from raw memory
        int mask = eventCapacity - 1;
        for (int i = 0; i < eventCount; i++)
        {
            EventEnvelope env = eventSlots[i & mask].Value;
            Assert.Equal(500u + (uint)i, env.TemplateId);
            Assert.Equal((ulong)(i * 10), env.Arg0);
            Assert.Equal((ulong)(i * 20), env.Arg1);
        }

        // Verify driver metrics post-events
        Assert.Equal((ulong)eventCount, memDriver.Metrics->ItemsProcessed);
        Assert.Equal(1UL, memDriver.Metrics->BatchesProcessed);
        Assert.Equal((ulong)(eventCount * sizeof(EventEnvelope)), memDriver.Metrics->BytesEgressed);

        // ---------------------------------------------------------------------
        // 2. Ingest Metrics
        // ---------------------------------------------------------------------
        const int metricCount = 2;
        int metricWireBytes =
            ObservabilityBatchHeader.HeaderSize + (metricCount * sizeof(MetricSnapshotFrame));
        byte* metricWireBuffer = stackalloc byte[metricWireBytes];

        *(ObservabilityBatchHeader*)metricWireBuffer = new ObservabilityBatchHeader(
            ObservabilityKind.Metrics,
            metricCount
        );
        var metricPayload = (MetricSnapshotFrame*)(
            metricWireBuffer + ObservabilityBatchHeader.HeaderSize
        );

        // Metric 1: TypeId = 10
        metricPayload[0].TimestampNs = Stopwatch.GetTimestamp();
        metricPayload[0].MetricTypeId = 10;
        metricPayload[0].NodeId = testNodeId;
        metricPayload[0].HighwayId = 0;
        metricPayload[0].PayloadSize = 8;
        *(ulong*)metricPayload[0].GetPayloadPtr() = 0xDEADBEEFUL;

        // Metric 2: TypeId = 20
        metricPayload[1].TimestampNs = Stopwatch.GetTimestamp();
        metricPayload[1].MetricTypeId = 20;
        metricPayload[1].NodeId = testNodeId;
        metricPayload[1].HighwayId = 1;
        metricPayload[1].PayloadSize = 8;
        *(ulong*)metricPayload[1].GetPayloadPtr() = 0xCAFEBABEUL;

        BatchDispatcher.IngestWireBatch(registry, metricWireBuffer, metricWireBytes);

        // Fix 3: Read via DoubleBufferReader to test the integrated registry and seqlock
        bool read10 = DoubleBufferReader.TryReadMetric(
            metricSlots,
            metricRegistry,
            metricTypeId: 10,
            frame: out MetricSnapshotFrame frame10
        );
        Assert.True(read10, "Failed to read Metric 10 via DoubleBufferReader.");
        Assert.Equal(10u, frame10.MetricTypeId);
        Assert.Equal(0xDEADBEEFUL, *(ulong*)frame10.GetPayloadPtr());

        bool read20 = DoubleBufferReader.TryReadMetric(
            metricSlots,
            metricRegistry,
            metricTypeId: 20,
            frame: out MetricSnapshotFrame frame20
        );
        Assert.True(read20, "Failed to read Metric 20 via DoubleBufferReader.");
        Assert.Equal(20u, frame20.MetricTypeId);
        Assert.Equal(0xCAFEBABEUL, *(ulong*)frame20.GetPayloadPtr());

        // ---------------------------------------------------------------------
        // 3. Verify Cumulative Driver Metrics (Events + Metrics)
        // ---------------------------------------------------------------------
        const ulong expectedTotalItems = eventCount + metricCount; // 5 + 2 = 7
        const ulong expectedTotalBatches = 2UL; // 1 event + 1 metric
        ulong expectedTotalBytes = (ulong)(
            (eventCount * sizeof(EventEnvelope)) + (metricCount * sizeof(MetricSnapshotFrame))
        );

        Assert.Equal(expectedTotalItems, memDriver.Metrics->ItemsProcessed);
        Assert.Equal(expectedTotalBatches, memDriver.Metrics->BatchesProcessed);
        Assert.Equal(expectedTotalBytes, memDriver.Metrics->BytesEgressed);
        Assert.True(memDriver.Metrics->LastTransitDurationTicks >= 0);
    }
}
