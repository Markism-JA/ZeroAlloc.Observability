using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace Observability.Reader.Tests;

public delegate void NativeActionRef<TState>(ref TState state);

public static class AllocationAssert
{
    private sealed class RunnerContext<TState>
        where TState : struct
    {
        public TState State;
        public NativeActionRef<TState> Action = null!;
        public int WarmupIterations;
        public int TestIterations;
        public long AllocatedBytes;
        public Exception? Exception;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void AssertZeroAlloc<TState>(
        ref TState state,
        NativeActionRef<TState> action,
        int warmupIterations = 64,
        int testIterations = 32
    )
        where TState : struct
    {
        var context = new RunnerContext<TState>
        {
            State = state,
            Action = action,
            WarmupIterations = warmupIterations,
            TestIterations = testIterations,
        };

        // ParameterizedThreadStart eliminates closure creation
        var thread = new Thread(static rawContext =>
        {
            var ctx = (RunnerContext<TState>)rawContext!;
            try
            {
                // 1. Warm-up pass: triggers Tier-0/Tier-1 JIT compilation, stubs, and statics
                for (int i = 0; i < ctx.WarmupIterations; i++)
                {
                    ctx.Action(ref ctx.State);
                }

                // 2. Clear out any artifacts generated during warmup
                GC.Collect(2, GCCollectionMode.Forced, blocking: true);
                GC.WaitForPendingFinalizers();
                GC.Collect(2, GCCollectionMode.Forced, blocking: true);

                // 3. Isolated thread-level measurement window
                long before = GC.GetAllocatedBytesForCurrentThread();

                for (int i = 0; i < ctx.TestIterations; i++)
                {
                    ctx.Action(ref ctx.State);
                }

                long after = GC.GetAllocatedBytesForCurrentThread();
                ctx.AllocatedBytes = after - before;
            }
            catch (Exception ex)
            {
                ctx.Exception = ex;
            }
        })
        {
            IsBackground = false,
            Priority = ThreadPriority.Highest,
        };

        thread.Start(context);
        thread.Join();

        if (context.Exception != null)
        {
            ExceptionDispatchInfo.Capture(context.Exception).Throw();
        }

        // Copy mutated state back to the caller
        state = context.State;

        // Assert strictly on the test thread, outside the monitored loop
        Assert.Equal(0, context.AllocatedBytes);
    }
}
