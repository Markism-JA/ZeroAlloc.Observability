using System.Runtime.InteropServices;
using Observability.Core.Egress;
using Observability.Reader.Engine;

namespace Observability.Reader.Tests;

public unsafe class SeqlockReaderTests
{
    [Fact]
    public void ReadSeqlock_ConcurrentWriterTearingFuzz_NeverProducesTornRead()
    {
        const int iterations = 1_000_000;
        var metricsBuffer = (EgressDaemonMetrics*)
            NativeMemory.AllocZeroed((nuint)sizeof(EgressDaemonMetrics));

        using var cts = new CancellationTokenSource();
        var ct = cts.Token;
        Task? writerTask = null;

        try
        {
            // Background writer thread: continuously flips all fields between 0xAAAAAAAAAAAAAAAA and 0x5555555555555555
            writerTask = Task.Run(() =>
            {
                ulong patternA = 0xAAAAAAAAAAAAAAAAUL;
                ulong patternB = 0x5555555555555555UL;
                bool toggle = false;

                while (!ct.IsCancellationRequested)
                {
                    ulong pattern = toggle ? patternA : patternB;
                    toggle = !toggle;

                    // 1. Begin write: increment Version to odd
                    Volatile.Write(ref metricsBuffer->Version, metricsBuffer->Version + 1);
                    Thread.MemoryBarrier();

                    // 2. Overwrite entire 128-byte payload across Cache Line 0 and Cache Line 1
                    metricsBuffer->TotalBatchesDrained = pattern;
                    metricsBuffer->TotalBytesDrained = pattern;
                    metricsBuffer->TotalIdleSweeps = pattern;
                    metricsBuffer->LastSweepTimestampTicks = (long)pattern;
                    metricsBuffer->LastSweepDurationTicks = (long)pattern;
                    metricsBuffer->MaxRingFillBps = (uint)(pattern & 0xFFFFFFFF);
                    metricsBuffer->ActiveRingCount = (uint)(pattern & 0xFFFFFFFF);

                    metricsBuffer->CurrentEpoch = pattern;
                    metricsBuffer->TotalFlushes = pattern;
                    metricsBuffer->LastFlushDurationTicks = (long)pattern;
                    metricsBuffer->PeakFlushDurationTicks = (long)pattern;
                    metricsBuffer->DriverErrorsTotal = pattern;

                    // 3. End write: increment Version to even
                    Thread.MemoryBarrier();
                    Volatile.Write(ref metricsBuffer->Version, metricsBuffer->Version + 1);
                }
            });

            // Spin until writer has completed at least one full publish cycle (Version >= 2)
            SpinWait.SpinUntil(() => Volatile.Read(ref metricsBuffer->Version) >= 2, 5000);

            // Reader thread: samples metrics 1,000,000 times
            for (int i = 0; i < iterations; i++)
            {
                var status = SeqlockReader.TryRead(metricsBuffer, out EgressDaemonMetrics snapshot);

                if (status == SeqlockReadStatus.Success)
                {
                    ulong expected = snapshot.TotalBatchesDrained;

                    if (expected == 0)
                        continue; // Guard against initial zero state

                    Assert.True(
                        expected == 0xAAAAAAAAAAAAAAAAUL || expected == 0x5555555555555555UL,
                        $"Torn read detected on iteration {i}! Unexpected bit pattern: 0x{expected:X16}"
                    );

                    // Verify Cache Line 0 fields
                    Assert.Equal(expected, snapshot.TotalBytesDrained);
                    Assert.Equal(expected, snapshot.TotalIdleSweeps);
                    Assert.Equal((long)expected, snapshot.LastSweepTimestampTicks);
                    Assert.Equal((long)expected, snapshot.LastSweepDurationTicks);
                    Assert.Equal((uint)(expected & 0xFFFFFFFF), snapshot.MaxRingFillBps);
                    Assert.Equal((uint)(expected & 0xFFFFFFFF), snapshot.ActiveRingCount);

                    // Verify Cache Line 1 fields
                    Assert.Equal(expected, snapshot.CurrentEpoch);
                    Assert.Equal(expected, snapshot.TotalFlushes);
                    Assert.Equal((long)expected, snapshot.LastFlushDurationTicks);
                    Assert.Equal((long)expected, snapshot.PeakFlushDurationTicks);
                    Assert.Equal(expected, snapshot.DriverErrorsTotal);
                }
            }
        }
        finally
        {
            cts.Cancel();
            if (writerTask != null)
            {
                try
                {
                    writerTask.Wait(TimeSpan.FromSeconds(5));
                }
                catch (AggregateException) { }
            }

            NativeMemory.Free(metricsBuffer);
        }
    }

    [Fact]
    public void ReadSeqlock_StalledWriter_TimesOutGracefully()
    {
        var metricsBuffer = (EgressDaemonMetrics*)
            NativeMemory.AllocZeroed((nuint)sizeof(EgressDaemonMetrics));

        try
        {
            // Set Version to an odd number (writer crashed or stalled mid-write)
            metricsBuffer->Version = 3;

            var status = SeqlockReader.TryRead(metricsBuffer, out _, maxRetries: 8);

            Assert.Equal(SeqlockReadStatus.WriterActiveOrCrashed, status);
        }
        finally
        {
            NativeMemory.Free(metricsBuffer);
        }
    }
}
