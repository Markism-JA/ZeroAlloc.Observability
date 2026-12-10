using System.Runtime.InteropServices;
using Observability.Core.Events;
using Observability.Core.Protocol;
using Observability.Runtime.Egress.Drivers;

namespace Observability.Runtime.Egress.Tests;

public sealed unsafe class DriverRegistryDispatchTests
{
    [StructLayout(LayoutKind.Sequential)]
    private struct DispatchTestContext
    {
        public long EventsReceived;
        public int ReturnCode;
    }

    /// <summary>
    /// INVARIANT: Broadcast Fan-Out
    /// Proves that DispatchEvents iterates the ActiveMask and invokes PushEvents
    /// on every currently registered, healthy unmanaged driver.
    /// </summary>
    [Fact]
    public void DispatchEvents_BroadcastsToAllActiveDrivers()
    {
        using var registry = new EgressDriverRegistry(maxDrivers: 64);

        DispatchTestContext* ctx0 = AllocateContext();
        DispatchTestContext* ctx1 = AllocateContext();
        DispatchTestContext* ctx2 = AllocateContext();

        try
        {
            var vTable = new EgressDriverVTable(
                pushEvents: &OnEvents,
                pushMetrics: null,
                flush: null
            );

            registry.RegisterDriver(context: ctx0, vTable: in vTable, out _);
            registry.RegisterDriver(context: ctx1, vTable: in vTable, out _);
            registry.RegisterDriver(context: ctx2, vTable: in vTable, out _);

            byte* dummyBatch = stackalloc byte[128];
            var header = (ObservabilityBatchHeader*)dummyBatch;
            *header = new ObservabilityBatchHeader(
                batchKind: ObservabilityKind.Events,
                itemCount: 10
            );

            // ACT: Dispatch contiguous batch
            registry.DispatchEvents(
                header: header,
                envelopes: (EventEnvelope*)(dummyBatch + 16),
                count: 10
            );

            // ASSERT: All registered drivers received the broadcast
            Assert.Equal(10, ctx0->EventsReceived);
            Assert.Equal(10, ctx1->EventsReceived);
            Assert.Equal(10, ctx2->EventsReceived);
        }
        finally
        {
            NativeMemory.AlignedFree(ctx0);
            NativeMemory.AlignedFree(ctx1);
            NativeMemory.AlignedFree(ctx2);
        }
    }

    /// <summary>
    /// INVARIANT: Safe RCU Teardown
    /// Proves that unregistering a driver clears its active bit immediately,
    /// causing later hardware bit-scans (TZCNT) to bypass the dead slot completely.
    /// </summary>
    [Fact]
    public void UnregisterDriver_ClearsActiveBit_BypassesSlot()
    {
        using var registry = new EgressDriverRegistry(maxDrivers: 64);
        DispatchTestContext* ctx0 = AllocateContext();
        DispatchTestContext* ctx1 = AllocateContext();

        try
        {
            var vTable = new EgressDriverVTable(
                pushEvents: &OnEvents,
                pushMetrics: null,
                flush: null
            );

            // Register 4 drivers with metrics slab binding (discarded for basic demux validation)
            uint id0 = registry.RegisterDriver(context: ctx0, vTable: in vTable, out _);
            uint id1 = registry.RegisterDriver(context: ctx1, vTable: in vTable, out _);

            ulong mask0 = 1UL << (int)id0;
            ulong mask1 = 1UL << (int)id1;

            Assert.True((registry.ActiveMask & mask0) != 0, "Driver 0 bit not set.");
            Assert.True((registry.ActiveMask & mask1) != 0, "Driver 1 bit not set.");

            // Unregister Driver 0
            registry.UnregisterDriver(id0);

            Assert.True((registry.ActiveMask & mask0) == 0, "Driver 0 bit not cleared.");
            Assert.True((registry.ActiveMask & mask1) != 0, "Driver 1 bit altered prematurely.");

            byte* dummyBatch = stackalloc byte[128];
            var header = (ObservabilityBatchHeader*)dummyBatch;
            *header = new ObservabilityBatchHeader(
                batchKind: ObservabilityKind.Events,
                itemCount: 5
            );

            // ACT: Dispatch after unregistration
            registry.DispatchEvents(
                header: header,
                envelopes: (EventEnvelope*)(dummyBatch + 16),
                count: 5
            );

            // ASSERT: Driver 0 bypassed, Driver 1 received
            Assert.Equal(0, ctx0->EventsReceived);
            Assert.Equal(5, ctx1->EventsReceived);
        }
        finally
        {
            NativeMemory.AlignedFree(ctx0);
            NativeMemory.AlignedFree(ctx1);
        }
    }

    /// <summary>
    /// INVARIANT: Circuit Breaker Eviction
    /// Proves that after 5 consecutive failures, a driver slot is automatically removed
    /// from ActiveMask so downstream sweeps bypass the failing driver.
    /// </summary>
    [Fact]
    public void DispatchEvents_TripsCircuitBreaker_AfterConsecutiveFailures()
    {
        using var registry = new EgressDriverRegistry(maxDrivers: 64);
        DispatchTestContext* faultyCtx = AllocateContext();
        DispatchTestContext* healthyCtx = AllocateContext();

        faultyCtx->ReturnCode = -1; // Force failure in callback
        healthyCtx->ReturnCode = EgressDriverVTable.Success;

        try
        {
            var vTable = new EgressDriverVTable(
                pushEvents: &OnEvents,
                pushMetrics: null,
                flush: null
            );

            uint faultyId = registry.RegisterDriver(context: faultyCtx, vTable: in vTable, out _);
            uint healthyId = registry.RegisterDriver(context: healthyCtx, vTable: in vTable, out _);

            byte* dummyBatch = stackalloc byte[128];
            var header = (ObservabilityBatchHeader*)dummyBatch;
            *header = new ObservabilityBatchHeader(
                batchKind: ObservabilityKind.Events,
                itemCount: 1
            );

            // Trigger MaxConsecutiveFailuresBeforeEviction (5) failures
            for (int i = 0; i < EgressDriverRegistry.MaxConsecutiveFailuresBeforeEviction; i++)
            {
                registry.DispatchEvents(header, (EventEnvelope*)(dummyBatch + 16), 1);
            }

            // Faulty driver should now be auto-evicted from ActiveMask
            ulong faultyMask = 1UL << (int)faultyId;
            Assert.True((registry.ActiveMask & faultyMask) == 0, "Circuit breaker did not trip.");

            // Healthy driver remains active
            ulong healthyMask = 1UL << (int)healthyId;
            Assert.True((registry.ActiveMask & healthyMask) != 0, "Healthy driver was affected.");

            // Dispatch one more batch
            registry.DispatchEvents(header, (EventEnvelope*)(dummyBatch + 16), 1);

            // Healthy received 5 + 1 = 6; faulty stopped accumulating
            Assert.Equal(6, healthyCtx->EventsReceived);
        }
        finally
        {
            NativeMemory.AlignedFree(faultyCtx);
            NativeMemory.AlignedFree(healthyCtx);
        }
    }

    /// <summary>
    /// INVARIANT: Strict Capacity Guardrails
    /// Proves that the unmanaged slot slab cannot overflow its maximum capacity.
    /// </summary>
    [Fact]
    public void Registry_Throws_WhenCapacityExceeded()
    {
        // Artificially restrict registry to 4 slots
        using var registry = new EgressDriverRegistry(maxDrivers: 4);

        var vTable = new EgressDriverVTable(pushEvents: null, pushMetrics: null, flush: null);
        void* dummyContext = (void*)0x1234;

        // Fill capacity
        registry.RegisterDriver(context: dummyContext, vTable: in vTable, out _);
        registry.RegisterDriver(context: dummyContext, vTable: in vTable, out _);
        registry.RegisterDriver(context: dummyContext, vTable: in vTable, out _);
        registry.RegisterDriver(context: dummyContext, vTable: in vTable, out _);

        Assert.Throws<InvalidOperationException>(() =>
            registry.RegisterDriver(context: dummyContext, vTable: in vTable, out _)
        );
    }

    /// <summary>
    /// INVARIANT: Monotonic Epoch Progression
    /// Proves that AdvanceEpoch atomically advances CurrentEpoch for lock-free sweep tracking.
    /// </summary>
    [Fact]
    public void AdvanceEpoch_IncrementsMonotonically()
    {
        using var registry = new EgressDriverRegistry(maxDrivers: 64);

        Assert.Equal(0ul, registry.CurrentEpoch);

        registry.AdvanceEpoch();
        Assert.Equal(1ul, registry.CurrentEpoch);

        registry.AdvanceEpoch();
        Assert.Equal(2ul, registry.CurrentEpoch);
    }

    #region Static Unmanaged Callbacks & Helpers

    private static DispatchTestContext* AllocateContext()
    {
        var ptr = (DispatchTestContext*)
            NativeMemory.AlignedAlloc((nuint)sizeof(DispatchTestContext), 64);
        NativeMemory.Clear(ptr, (nuint)sizeof(DispatchTestContext));
        ptr->ReturnCode = EgressDriverVTable.Success;
        return ptr;
    }

    private static int OnEvents(
        void* context,
        ObservabilityBatchHeader* header,
        EventEnvelope* events,
        int count
    )
    {
        var ctx = (DispatchTestContext*)context;
        Interlocked.Add(ref ctx->EventsReceived, count);
        return ctx->ReturnCode;
    }

    #endregion
}
