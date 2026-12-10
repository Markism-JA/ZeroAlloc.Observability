using System.Runtime.InteropServices;
using Observability.Core.Egress;
using Observability.Core.Events;
using Observability.Core.Protocol;
using Observability.Runtime.Egress.Drivers;

namespace Observability.Runtime.Egress.Tests;

public sealed unsafe class DriverMetricsSlabTests
{
    [StructLayout(LayoutKind.Sequential)]
    private struct TestDriverContext
    {
        public EgressDriverMetrics* Metrics;
    }

    [Fact]
    public void DriverMetrics_Are64ByteAligned_AndPreventFalseSharing()
    {
        using var registry = new EgressDriverRegistry(maxDrivers: 4);

        var vTable = new EgressDriverVTable(
            pushEvents: &OnPushEvents,
            pushMetrics: null,
            flush: null
        );

        registry.RegisterDriver((void*)0x1, in vTable, out EgressDriverMetrics* m0);
        registry.RegisterDriver((void*)0x2, in vTable, out EgressDriverMetrics* m1);

        // Verify alignment to 64-byte boundary
        Assert.True(((nuint)m0 & 63) == 0, "m0 is not 64-byte aligned.");
        Assert.True(((nuint)m1 & 63) == 0, "m1 is not 64-byte aligned.");

        // Verify memory offset distance between slots is exactly 64 bytes
        Assert.Equal((nuint)64, (nuint)m1 - (nuint)m0);

        // Mutate metrics concurrently/independently
        m0->BatchesProcessed = 100;
        m0->Custom0 = 0xAA;

        m1->BatchesProcessed = 200;
        m1->Custom0 = 0xBB;

        Assert.Equal(100UL, m0->BatchesProcessed);
        Assert.Equal(0xAAUL, m0->Custom0);

        Assert.Equal(200UL, m1->BatchesProcessed);
        Assert.Equal(0xBBUL, m1->Custom0);
    }

    [Fact]
    public void Driver_PopulatesMetrics_OnDispatch()
    {
        using var registry = new EgressDriverRegistry(maxDrivers: 4);

        var ctx = stackalloc TestDriverContext[1];
        var vTable = new EgressDriverVTable(
            pushEvents: &OnPushEventsCount,
            pushMetrics: null,
            flush: null,
            start: null,
            stop: null
        );

        uint id = registry.RegisterDriver(ctx, in vTable, out EgressDriverMetrics* driverMetrics);
        ctx->Metrics = driverMetrics;

        byte* dummyBatch = stackalloc byte[128];
        var header = (ObservabilityBatchHeader*)dummyBatch;
        *header = new ObservabilityBatchHeader(ObservabilityKind.Events, 10);

        registry.DispatchEvents(header, (EventEnvelope*)(dummyBatch + 16), 10);

        Assert.Equal(10UL, driverMetrics->ItemsProcessed);
        Assert.Equal(1UL, driverMetrics->BatchesProcessed);
    }

    #region Callbacks

    private static int OnPushEvents(
        void* ctx,
        ObservabilityBatchHeader* h,
        EventEnvelope* e,
        int c
    ) => EgressDriverVTable.Success;

    private static int OnPushEventsCount(
        void* ctx,
        ObservabilityBatchHeader* h,
        EventEnvelope* e,
        int c
    )
    {
        var context = (TestDriverContext*)ctx;
        if (context != null && context->Metrics != null)
        {
            EgressDriverMetrics* m = context->Metrics;
            Volatile.Write(ref m->Version, m->Version + 1);
            m->BatchesProcessed++;
            m->ItemsProcessed += (ulong)c;
            Volatile.Write(ref m->Version, m->Version + 1);
        }

        return EgressDriverVTable.Success;
    }

    #endregion
}
