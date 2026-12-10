using System.Diagnostics;
using System.Runtime.InteropServices;
using Observability.Core.Control;
using Observability.Runtime.Control.Driver;
using Observability.Runtime.Control.Router;
using Observability.Runtime.Control.Sink;
using Observability.Runtime.Control.Tests.Harness;
using Xunit.Abstractions;

namespace Observability.Runtime.Control.Tests;

public unsafe class ControlPerformanceAndStressTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly ControlDriverRegistry _registry = new();
    private readonly ZeroAllocCounters* _counters;
    private readonly byte _driverId;

    public ControlPerformanceAndStressTests(ITestOutputHelper output)
    {
        _output = output;

        _counters = (ZeroAllocCounters*)
            NativeMemory.AlignedAlloc((nuint)sizeof(ZeroAllocCounters), 64);
        NativeMemory.Clear(_counters, (nuint)sizeof(ZeroAllocCounters));

        var vTable = new ControlDriverVTable(
            instructControlChange: null,
            receiveControlResponse: &ZeroAllocHarnessDispatch.OnReceiveControlResponse,
            start: null,
            stop: null
        );

        // Bind _counters directly as the opaque context
        _driverId = _registry.RegisterDriver(_counters, in vTable);
    }

    public void Dispose()
    {
        NativeMemory.AlignedFree(_counters);
        _registry.Dispose();
    }

    [Fact]
    public void SteadyStateDispatchAndAck_HasAbsoluteZeroAllocations()
    {
        using var router = new ControlRouter(_registry, ControlOptions.Default);

        var commandSink = new UnmanagedCommandSink(
            context: _counters,
            tryEnqueue: &ZeroAllocHarnessDispatch.TryEnqueueCommand
        );

        router.BindCommandSink(commandSink);
        router.Start();

        UnmanagedAckSink ackSink = router.AcquireAckSink();

        ushort token = (ushort)(
            (
                (_driverId & ControlRouter.RouteTokenDriverMask)
                << ControlRouter.RouteTokenDriverShift
            ) | (10 & ControlRouter.RouteTokenClientMask)
        );

        var cmd = new DiagnosticGateCommandWireFrame
        {
            CorrelationId = 0x1,
            Opcode = DiagnosticGateWireOpcode.SetGlobalLevel,
            Level = 3,
            TargetNodeId = 1,
        };

        var ack = new DiagnosticAckWireFrame
        {
            CorrelationId = 0x1,
            StatusCode = DiagnosticStatusCode.Ok,
            OpCode = DiagnosticGateWireOpcode.SetGlobalLevel,
            RespondingNodeId = 1,
        };

        // Warm-up to ensure JIT compilation does not introduce initial allocations
        for (int i = 0; i < 10_000; i++)
        {
            router.DispatchCommand(token, &cmd);
            ackSink.Ack(token, in ack);
        }

        const int iterations = 1_000_000;

        GC.Collect(2, GCCollectionMode.Forced, true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, true);

        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        long startTimestamp = Stopwatch.GetTimestamp();

        for (int i = 0; i < iterations; i++)
        {
            router.DispatchCommand(token, &cmd);
            ackSink.Ack(token, in ack);
        }

        long elapsedTicks = Stopwatch.GetTimestamp() - startTimestamp;
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();

        double elapsedSeconds = (double)elapsedTicks / Stopwatch.Frequency;
        double opsPerSec = (iterations * 2) / elapsedSeconds;
        double nsPerDuplexOp = (elapsedSeconds * 1_000_000_000) / iterations;
        long totalBytesAllocated = allocAfter - allocBefore;

        _output.WriteLine("=== ZERO-ALLOCATION VERIFICATION ===");
        _output.WriteLine(
            $"Operations:        {iterations:N0} duplex passes ({iterations * 2:N0} total frames)"
        );
        _output.WriteLine($"Elapsed Time:      {elapsedSeconds * 1000:F2} ms");
        _output.WriteLine($"Throughput:        {opsPerSec:N0} ops/sec");
        _output.WriteLine(
            $"Latency/Pass:      {nsPerDuplexOp:F2} ns (Command Dispatch + ACK Emit)"
        );
        _output.WriteLine($"Total Allocated:   {totalBytesAllocated} bytes");

        Assert.Equal(0, totalBytesAllocated);
        Assert.True(_counters->CommandsReceived >= iterations);
        Assert.True(_counters->AcksReceived >= iterations);
    }

    [Fact]
    public void ConcurrentHammering_MaintainsIntegrityUnderLoad()
    {
        using var router = new ControlRouter(_registry, ControlOptions.Default);

        var commandSink = new UnmanagedCommandSink(
            context: _counters,
            tryEnqueue: &ZeroAllocHarnessDispatch.TryEnqueueCommand
        );

        router.BindCommandSink(commandSink);
        router.Start();

        UnmanagedAckSink ackSink = router.AcquireAckSink();

        const int threadCount = 8;
        const int opsPerThread = 500_000;
        long totalExpected = (long)threadCount * opsPerThread;

        _counters->CommandsReceived = 0;
        _counters->AcksReceived = 0;

        var barrier = new Barrier(threadCount);
        long startTimestamp = 0;

        Parallel.For(
            0,
            threadCount,
            new ParallelOptions { MaxDegreeOfParallelism = threadCount },
            threadId =>
            {
                ushort token = (ushort)(
                    (
                        (_driverId & ControlRouter.RouteTokenDriverMask)
                        << ControlRouter.RouteTokenDriverShift
                    ) | ((ushort)threadId & ControlRouter.RouteTokenClientMask)
                );

                var cmd = new DiagnosticGateCommandWireFrame
                {
                    CorrelationId = (uint)threadId,
                    Opcode = DiagnosticGateWireOpcode.QueryState,
                    TargetNodeId = 1,
                };

                var ack = new DiagnosticAckWireFrame
                {
                    CorrelationId = (uint)threadId,
                    StatusCode = DiagnosticStatusCode.Ok,
                    OpCode = DiagnosticGateWireOpcode.QueryState,
                    RespondingNodeId = 1,
                };

                barrier.SignalAndWait();

                if (threadId == 0)
                {
                    startTimestamp = Stopwatch.GetTimestamp();
                }

                for (int i = 0; i < opsPerThread; i++)
                {
                    router.DispatchCommand(token, &cmd);
                    ackSink.Ack(token, in ack);
                }
            }
        );

        long elapsedTicks = Stopwatch.GetTimestamp() - startTimestamp;
        double elapsedSeconds = (double)elapsedTicks / Stopwatch.Frequency;
        double aggregateOpsPerSec = (totalExpected * 2) / elapsedSeconds;

        _output.WriteLine("=== CONCURRENT STRESS RESULTS ===");
        _output.WriteLine($"Threads:           {threadCount}");
        _output.WriteLine($"Total Duplex Ops:  {totalExpected:N0}");
        _output.WriteLine($"Elapsed Time:      {elapsedSeconds * 1000:F2} ms");
        _output.WriteLine($"Aggregate Rate:    {aggregateOpsPerSec:N0} frames/sec");
        _output.WriteLine(
            $"Final Commands:    {Volatile.Read(ref _counters->CommandsReceived):N0}"
        );
        _output.WriteLine($"Final ACKs:        {Volatile.Read(ref _counters->AcksReceived):N0}");

        Assert.Equal(totalExpected, Volatile.Read(ref _counters->CommandsReceived));
        Assert.Equal(totalExpected, Volatile.Read(ref _counters->AcksReceived));
    }

    [Fact]
    public void TeardownUnderConcurrentDispatch_DoesNotCrashOrCorruptMemory()
    {
        var router = new ControlRouter(_registry, ControlOptions.Default);

        var commandSink = new UnmanagedCommandSink(
            context: _counters,
            tryEnqueue: &ZeroAllocHarnessDispatch.TryEnqueueCommand
        );

        router.BindCommandSink(commandSink);
        router.Start();

        UnmanagedAckSink ackSink = router.AcquireAckSink();

        ushort token = (ushort)(
            (
                (_driverId & ControlRouter.RouteTokenDriverMask)
                << ControlRouter.RouteTokenDriverShift
            ) | (1 & ControlRouter.RouteTokenClientMask)
        );

        var cts = new CancellationTokenSource();
        int completedDispatches = 0;
        int droppedOrDisposed = 0;

        // Launch background hammer threads
        var hammerTask = Task.Run(() =>
        {
            Parallel.For(
                0,
                4,
                _ =>
                {
                    var cmd = new DiagnosticGateCommandWireFrame { CorrelationId = 1 };
                    var ack = new DiagnosticAckWireFrame { CorrelationId = 1 };

                    while (!cts.Token.IsCancellationRequested)
                    {
                        try
                        {
                            sbyte status = router.DispatchCommand(token, &cmd);
                            ackSink.Ack(token, in ack);

                            if (status == DiagnosticStatusCode.Ok)
                                Interlocked.Increment(ref completedDispatches);
                            else
                                Interlocked.Increment(ref droppedOrDisposed);
                        }
                        catch (ObjectDisposedException)
                        {
                            Interlocked.Increment(ref droppedOrDisposed);
                        }
                    }
                }
            );
        });

        Thread.Sleep(25);

        // Tear down the router while active threads are in the middle of dispatching
        router.Dispose();

        cts.Cancel();
        hammerTask.Wait(TimeSpan.FromSeconds(2));

        _output.WriteLine("=== TEARDOWN RACE TEST COMPLETED ===");
        _output.WriteLine($"Successful In-Flight: {completedDispatches:N0}");
        _output.WriteLine($"Graceful Rejections:  {droppedOrDisposed:N0}");

        Assert.True(completedDispatches > 0);
    }
}
