using System.Runtime.InteropServices;
using Observability.Core.Egress;
using Observability.Core.Events;
using Observability.Core.Protocol;
using Observability.Runtime.Egress.Drivers;
using Observability.Runtime.Egress.Engine;

namespace Observability.Runtime.Egress.Tests;

public sealed unsafe class DriverFaultIsolationTests
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FaultTestContext
    {
        public int ErrorCodeToReturn;
        public int Invocations;
    }

    [Fact]
    public void Driver_NonZeroReturn_RecordsFaultAndIncrementsErrorCount()
    {
        using var registry = new EgressDriverRegistry(maxDrivers: 4);

        var metrics = stackalloc EgressDaemonMetrics[1];
        NativeMemory.Clear(metrics, (nuint)sizeof(EgressDaemonMetrics));

        byte* logPartition = stackalloc byte[64 + (16 * sizeof(DaemonDiagnosticEvent))];
        NativeMemory.Clear(logPartition, (nuint)(64 + (16 * sizeof(DaemonDiagnosticEvent))));
        var log = new DaemonDiagnosticLog(logPartition, capacity: 16);

        registry.BindTelemetry(metrics, log);

        var ctx = new FaultTestContext { ErrorCodeToReturn = 0x1042 };
        var vTable = new EgressDriverVTable(
            pushEvents: &OnPushEventsFault,
            pushMetrics: null,
            flush: null
        );

        uint driverId = registry.RegisterDriver(&ctx, in vTable, out _);

        byte* dummyBatch = stackalloc byte[128];
        var header = (ObservabilityBatchHeader*)dummyBatch;
        *header = new ObservabilityBatchHeader(ObservabilityKind.Events, 1);

        // ACT: Dispatch event that causes driver to return 0x1042
        registry.DispatchEvents(header, (EventEnvelope*)(dummyBatch + 16), 1);

        // ASSERT
        Assert.Equal(1UL, metrics->DriverErrorsTotal);

        EgressDriverSlot* slot = registry.GetSlot(driverId);
        Assert.Equal(1u, slot->ConsecutiveFailures);
        Assert.Equal(1u, slot->TotalFailures);

        // Verify diagnostic log entry
        long cursor = *(long*)logPartition;
        Assert.Equal(1L, cursor);

        var events = (DaemonDiagnosticEvent*)(logPartition + 64);
        Assert.Equal(DaemonEventKind.DriverFaulted, events[0].Kind);
        Assert.Equal(driverId, events[0].DriverId);
        Assert.Equal(0x1042, events[0].LastErrorCode);
        Assert.Equal(1u, events[0].ConsecutiveFailures);
    }

    [Fact]
    public void Driver_CircuitBreaker_TripsAndEvictsDriver_AfterThreshold()
    {
        using var registry = new EgressDriverRegistry(maxDrivers: 4);

        var metrics = stackalloc EgressDaemonMetrics[1];
        NativeMemory.Clear(metrics, (nuint)sizeof(EgressDaemonMetrics));

        byte* logPartition = stackalloc byte[64 + (32 * sizeof(DaemonDiagnosticEvent))];
        NativeMemory.Clear(logPartition, (nuint)(64 + (32 * sizeof(DaemonDiagnosticEvent))));
        var log = new DaemonDiagnosticLog(logPartition, capacity: 32);

        registry.BindTelemetry(metrics, log);

        var ctx = new FaultTestContext { ErrorCodeToReturn = 0x0500 };
        var vTable = new EgressDriverVTable(
            pushEvents: &OnPushEventsFault,
            pushMetrics: null,
            flush: null
        );

        uint failingId = registry.RegisterDriver(&ctx, in vTable, out _);

        byte* dummyBatch = stackalloc byte[128];
        var header = (ObservabilityBatchHeader*)dummyBatch;
        *header = new ObservabilityBatchHeader(ObservabilityKind.Events, 1);

        // Trigger 4 failures: Driver should remain active
        for (int i = 0; i < 4; i++)
        {
            registry.DispatchEvents(header, (EventEnvelope*)(dummyBatch + 16), 1);
            Assert.True(registry.ActiveMask != 0, "Driver was prematurely evicted.");
        }

        // 5th failure crosses MaxConsecutiveFailuresBeforeEviction (5)
        registry.DispatchEvents(header, (EventEnvelope*)(dummyBatch + 16), 1);

        // ASSERT: ActiveMask bit must be cleared automatically by the circuit breaker
        Assert.Equal(0UL, registry.ActiveMask);

        // Verify DriverAutoDisabled logged
        var events = (DaemonDiagnosticEvent*)(logPartition + 64);
        long cursor = *(long*)logPartition;
        Assert.True(cursor >= 6); // 5 faults + 1 auto-disabled

        DaemonDiagnosticEvent autoDisabledEvent = events[(cursor - 1) & 31];
        Assert.Equal(DaemonEventKind.DriverAutoDisabled, autoDisabledEvent.Kind);
        Assert.Equal(failingId, autoDisabledEvent.DriverId);
        Assert.Equal(5u, autoDisabledEvent.ConsecutiveFailures);

        // Subsequent dispatches must bypass this driver entirely
        int beforeInvocations = ctx.Invocations;
        registry.DispatchEvents(header, (EventEnvelope*)(dummyBatch + 16), 1);
        Assert.Equal(beforeInvocations, ctx.Invocations);
    }

    private static int OnPushEventsFault(
        void* context,
        ObservabilityBatchHeader* header,
        EventEnvelope* envelopes,
        int count
    )
    {
        var ctx = (FaultTestContext*)context;
        ctx->Invocations++;
        return ctx->ErrorCodeToReturn;
    }
}
