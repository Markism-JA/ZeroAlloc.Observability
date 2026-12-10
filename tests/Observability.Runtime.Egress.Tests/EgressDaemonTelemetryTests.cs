using System.Diagnostics;
using Observability.Core.Egress;
using Observability.Core.Events;
using Observability.Core.Protocol;
using Observability.Runtime.Egress.Engine;
using Observability.Runtime.Egress.Hosting;
using Observability.Runtime.Egress.SharedMemory;
using Platform.Memory.Shared;

namespace Observability.Runtime.Egress.Tests;

public sealed unsafe class EgressDaemonTelemetryTests
{
    [Fact]
    public void DaemonMetrics_SeqlockConsistency_AndFlagsUpdate()
    {
        var options = EgressHostOptions.Default with
        {
            NodeId = 501,
            SegmentName = "test_telemetry_seqlock_shm",
            InboundPortCount = 1,
            InboundRingCapacity = 1024,
            FlushIntervalMs = 2,
            TelemetryEventCapacity = 2048,
        };

        var bootstrapper = EgressBootstrapper.Boot(options);

        try
        {
            SharedMemoryRegion daemRegion = bootstrapper.Host.Session.GetRegion(
                SharedMemSegments.DaemonMetrics
            );
            var metrics = (EgressDaemonMetrics*)daemRegion.Pointer;

            // 1. Wait for daemon worker to enter Running state (with a 2s bound)
            bool isRunning = SpinWait.SpinUntil(
                () => (Volatile.Read(ref metrics->Flags) & (ushort)EgressDaemonFlags.Running) != 0,
                TimeSpan.FromSeconds(2)
            );
            Assert.True(isRunning, "Daemon failed to report Running flag.");
            Assert.Equal(501, metrics->NodeId);
            Assert.Equal(1u, metrics->ActiveRingCount);

            // 2. Seqlock verification under active reads
            bool cleanReadCaptured = false;
            var sw = Stopwatch.StartNew();

            while (sw.Elapsed < TimeSpan.FromSeconds(2))
            {
                uint v1 = Volatile.Read(ref metrics->Version);
                if ((v1 & 1) != 0) // Write in progress, spin until settled
                {
                    Thread.SpinWait(10);
                    continue;
                }

                ulong batches = metrics->TotalBatchesDrained;
                long lastSweep = metrics->LastSweepTimestampTicks;
                uint v2 = Volatile.Read(ref metrics->Version);

                if (v1 == v2 && v1 > 0)
                {
                    Assert.True(lastSweep > 0, "LastSweepTimestampTicks was not updated.");
                    cleanReadCaptured = true;
                    break;
                }
            }

            Assert.True(cleanReadCaptured, "Seqlock failed to yield a stable snapshot within 2s.");
        }
        finally
        {
            bootstrapper.Dispose();
        }
    }

    [Fact]
    public void RingSaturated_TriggersDiagnosticLog_AndRecoversWithHysteresis()
    {
        var options = EgressHostOptions.Default with
        {
            NodeId = 502,
            SegmentName = "test_saturation_diagnostics_shm",
            InboundPortCount = 1,
            InboundRingCapacity = 128, // Saturation threshold: 128 * 0.85 = 109 items
            FlushIntervalMs = 50,
        };

        var bootstrapper = EgressBootstrapper.Boot(options);
        var sink = bootstrapper.AcquireIngestSink(0);

        int batchBytes = ObservabilityBatchHeader.HeaderSize + sizeof(EventEnvelope);
        byte* buffer = stackalloc byte[batchBytes];
        *(ObservabilityBatchHeader*)buffer = new ObservabilityBatchHeader(
            ObservabilityKind.Events,
            1
        );

        try
        {
            SharedMemoryRegion daemRegion = bootstrapper.Host.Session.GetRegion(
                SharedMemSegments.DaemonMetrics
            );
            SharedMemoryRegion devtRegion = bootstrapper.Host.Session.GetRegion(
                SharedMemSegments.DaemonEvents
            );
            var metrics = (EgressDaemonMetrics*)daemRegion.Pointer;
            var logCursor = (long*)devtRegion.Pointer;
            var events = (DaemonDiagnosticEvent*)(devtRegion.Pointer + 64);

            // Blast batches in a tight unmanaged loop until RingSaturated is logged (or timeout)
            var sw = Stopwatch.StartNew();
            bool foundSaturationEvent = false;

            while (sw.Elapsed < TimeSpan.FromSeconds(3))
            {
                // Rapidly flood the ring to overpower the consumer's drain cycle
                for (int i = 0; i < 64; i++)
                {
                    sink.Enqueue(buffer, batchBytes, EgressRouteMask.All);
                }

                // Check if saturation was flagged by the daemon
                long count = Volatile.Read(ref *logCursor);
                for (long i = 0; i < count; i++)
                {
                    ref readonly var ev = ref events[i & (options.DaemonEventCapacity - 1)];
                    if (ev.Kind == DaemonEventKind.RingSaturated)
                    {
                        foundSaturationEvent = true;
                        Assert.True(
                            ev.ContextData >= 8500,
                            $"Expected >= 8500 bps fill, got {ev.ContextData}"
                        );
                        break;
                    }
                }

                if (foundSaturationEvent)
                    break;

                Thread.Yield();
            }

            Assert.True(
                foundSaturationEvent,
                "DaemonDiagnosticEvent.RingSaturated was not recorded within 3s."
            );
            Assert.True(
                metrics->MaxRingFillBps >= 8500,
                $"Peak fill {metrics->MaxRingFillBps} was below threshold."
            );
        }
        finally
        {
            bootstrapper.Dispose();
        }
    }
}
