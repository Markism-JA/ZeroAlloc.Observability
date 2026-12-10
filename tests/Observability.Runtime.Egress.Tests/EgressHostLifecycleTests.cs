using System.Diagnostics;
using System.Runtime.InteropServices;
using Observability.Core.Egress;
using Observability.Core.Events;
using Observability.Core.Protocol;
using Observability.Runtime.Egress.Drivers;
using Observability.Runtime.Egress.Engine;
using Observability.Runtime.Egress.Hosting;
using Observability.Runtime.Egress.SharedMemory;
using Platform.Memory.Shared;

namespace Observability.Runtime.Egress.Tests;

public sealed unsafe class EgressHostLifecycleTests
{
    [StructLayout(LayoutKind.Sequential)]
    private struct LifecycleTestContext
    {
        public long EventsReceived;
        public long FlushCount;
    }

    [Fact]
    public void Bootstrapper_ValidatesOptions_OnStartup()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            EgressBootstrapper.Boot(new EgressHostOptions { InboundPortCount = 0 })
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            EgressBootstrapper.Boot(new EgressHostOptions { InboundPortCount = 65 })
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            EgressBootstrapper.Boot(new EgressHostOptions { FlushIntervalMs = -1 })
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            EgressBootstrapper.Boot(new EgressHostOptions { InboundRingCapacity = 1000 })
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            EgressBootstrapper.Boot(new EgressHostOptions { TelemetryEventCapacity = 1000 })
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            EgressBootstrapper.Boot(new EgressHostOptions { DaemonEventCapacity = 100 })
        );
    }

    [Fact]
    public void AcquireIngestSink_Throws_WhenPortOutOfRange_OrDisposed()
    {
        var options = EgressHostOptions.Default with
        {
            NodeId = 201,
            SegmentName = "test_lifecycle_ports_shm",
            InboundPortCount = 2,
        };

        var bootstrapper = EgressBootstrapper.Boot(options);

        try
        {
            var sink0 = bootstrapper.AcquireIngestSink(0);
            var sink1 = bootstrapper.AcquireIngestSink(1);
            Assert.True(sink0.Context != null);
            Assert.True(sink1.Context != null);

            Assert.Throws<ArgumentOutOfRangeException>(() => bootstrapper.AcquireIngestSink(-1));
            Assert.Throws<ArgumentOutOfRangeException>(() => bootstrapper.AcquireIngestSink(2));
        }
        finally
        {
            bootstrapper.Dispose();
        }

        Assert.Throws<ObjectDisposedException>(() => bootstrapper.AcquireIngestSink(0));
    }

    [Fact]
    public void Dispose_InvokesTerminalDrain_AndFlushesDrivers()
    {
        const int eventCapacity = 1024;
        const int daemonCapacity = 256;

        var options = EgressHostOptions.Default with
        {
            NodeId = 202,
            SegmentName = "test_lifecycle_drain_shm",
            InboundPortCount = 1,
            InboundRingCapacity = 1024,
            FlushIntervalMs = 10000,
            TelemetryEventCapacity = eventCapacity,
            DaemonEventCapacity = daemonCapacity,
        };

        var bootstrapper = EgressBootstrapper.Boot(options);

        var ctx = (LifecycleTestContext*)
            NativeMemory.AlignedAlloc((nuint)sizeof(LifecycleTestContext), 64);
        NativeMemory.Clear(ctx, (nuint)sizeof(LifecycleTestContext));

        int batchBytes = ObservabilityBatchHeader.HeaderSize + sizeof(EventEnvelope);
        byte* wireBuffer = (byte*)NativeMemory.AlignedAlloc((nuint)batchBytes, 64);
        NativeMemory.Clear(wireBuffer, (nuint)batchBytes);

        try
        {
            var vTable = new EgressDriverVTable(
                pushEvents: &OnEvents,
                pushMetrics: null,
                flush: &OnFlush
            );

            // Slot 0 is reserved for SharedMemoryStoreDriver; a custom driver receives Slot 1
            uint testDriverId = bootstrapper.Registry.RegisterDriver(ctx, in vTable, out _);
            Assert.Equal(1u, testDriverId);

            var sink = bootstrapper.AcquireIngestSink(0);
            var header = (ObservabilityBatchHeader*)wireBuffer;
            *header = new ObservabilityBatchHeader(ObservabilityKind.Events, 1);

            for (int i = 0; i < 50; i++)
            {
                var env = (EventEnvelope*)(wireBuffer + ObservabilityBatchHeader.HeaderSize);
                *env = new EventEnvelope(
                    timestampNs: Stopwatch.GetTimestamp(),
                    templateId: 0x01000001,
                    nodeId: options.NodeId,
                    highwayId: 0,
                    level: 0,
                    arg0: (ulong)i,
                    arg1: 0
                );

                bool success = sink.Enqueue(wireBuffer, batchBytes, routeMask: EgressRouteMask.All);
                Assert.True(success, "Failed to enqueue batch.");
            }

            SharedMemoryRegion evntRegion = bootstrapper.Host.Session.GetRegion(
                SharedMemSegments.EventWindow
            );
            SharedMemoryRegion daemRegion = bootstrapper.Host.Session.GetRegion(
                SharedMemSegments.DaemonMetrics
            );

            var eventCursorPtr = (long*)evntRegion.Pointer;
            var daemonStats = (EgressDaemonMetrics*)daemRegion.Pointer;

            Thread.Sleep(25);

            // Inspect cursor advancement
            Assert.True(
                Volatile.Read(ref *eventCursorPtr) >= 50,
                "Events were not committed to EVNT partition."
            );

            // Inspect DAEM partition metrics
            uint v1 = Volatile.Read(ref daemonStats->Version);
            Assert.True((v1 & 1) == 0, "Metrics seqlock remained in write state.");
            Assert.True(daemonStats->TotalBatchesDrained >= 50);

            // ACT: Dispose executes terminal drain and flush
            bootstrapper.Dispose();

            Assert.Equal(50, ctx->EventsReceived);
            Assert.True(ctx->FlushCount > 0, "Driver was not flushed during terminal teardown.");
        }
        finally
        {
            NativeMemory.AlignedFree(wireBuffer);
            NativeMemory.AlignedFree(ctx);
        }
    }

    #region Static Callbacks

    private static int OnEvents(
        void* context,
        ObservabilityBatchHeader* header,
        EventEnvelope* events,
        int count
    )
    {
        var ctx = (LifecycleTestContext*)context;
        Interlocked.Add(ref ctx->EventsReceived, count);
        return EgressDriverVTable.Success;
    }

    private static int OnFlush(void* context)
    {
        var ctx = (LifecycleTestContext*)context;
        Interlocked.Increment(ref ctx->FlushCount);
        return EgressDriverVTable.Success;
    }

    #endregion
}
