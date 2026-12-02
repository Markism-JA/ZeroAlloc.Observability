using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core;
using Observability.Probe.Primitives;
using Observability.Runtime.Probe.Gating;

namespace Observability.Runtime.Probe.Tests;

public sealed class DiagnosticGateTests
{
    private static unsafe DiagnosticGate CreateGate(
        DiagnosticLevel defaultLevel = DiagnosticLevel.Info
    )
    {
        DiagnosticGate gate = default;
        Unsafe.InitBlockUnaligned(&gate, 0, (uint)sizeof(DiagnosticGate));
        gate.SetGlobalLevel(defaultLevel);
        return gate;
    }

    [Fact]
    public unsafe void StructLayout_MatchesL1CacheLineBoundary()
    {
        Assert.Equal(128, sizeof(DiagnosticGate));
        Assert.Equal(
            0,
            Marshal.OffsetOf<DiagnosticGate>(nameof(DiagnosticGate.GlobalLevel)).ToInt32()
        );
        Assert.Equal(
            1,
            Marshal.OffsetOf<DiagnosticGate>(nameof(DiagnosticGate.HasOverrides)).ToInt32()
        );
    }

    [Theory]
    [InlineData(DiagnosticLevel.Critical, true)]
    [InlineData(DiagnosticLevel.Error, true)]
    [InlineData(DiagnosticLevel.Warning, true)]
    [InlineData(DiagnosticLevel.Info, true)]
    [InlineData(DiagnosticLevel.Debug, false)]
    [InlineData(DiagnosticLevel.Trace, false)]
    public void IsEnabled_FastPath_RespectsGlobalThreshold(
        DiagnosticLevel candidateLevel,
        bool expected
    )
    {
        DiagnosticGate gate = CreateGate(DiagnosticLevel.Info);

        Assert.Equal(0, gate.HasOverrides);
        bool result = gate.IsEnabled(candidateLevel, highwayId: 0);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void IsEnabled_WhenOff_RejectsAllLevels()
    {
        DiagnosticGate gate = CreateGate(DiagnosticLevel.Off);

        Assert.False(gate.IsEnabled(DiagnosticLevel.Critical, highwayId: 0));
        Assert.False(gate.IsEnabled(DiagnosticLevel.Error, highwayId: 0));
        Assert.False(gate.IsEnabled(DiagnosticLevel.Warning, highwayId: 0));
        Assert.False(gate.IsEnabled(DiagnosticLevel.Info, highwayId: 0));
        Assert.False(gate.IsEnabled(DiagnosticLevel.Debug, highwayId: 0));
        Assert.False(gate.IsEnabled(DiagnosticLevel.Trace, highwayId: 0));
    }

    [Fact]
    public void IsEnabled_WhenTrace_AcceptsAllLevels()
    {
        DiagnosticGate gate = CreateGate(DiagnosticLevel.Trace);

        Assert.True(gate.IsEnabled(DiagnosticLevel.Critical, highwayId: 0));
        Assert.True(gate.IsEnabled(DiagnosticLevel.Error, highwayId: 0));
        Assert.True(gate.IsEnabled(DiagnosticLevel.Warning, highwayId: 0));
        Assert.True(gate.IsEnabled(DiagnosticLevel.Info, highwayId: 0));
        Assert.True(gate.IsEnabled(DiagnosticLevel.Debug, highwayId: 0));
        Assert.True(gate.IsEnabled(DiagnosticLevel.Trace, highwayId: 0));
    }

    [Fact]
    public void SetHighwayLevel_ElevatesSpecificHighway_WithoutAffectingPeers()
    {
        DiagnosticGate gate = CreateGate(DiagnosticLevel.Warning);
        byte targetHighway = 3;
        byte peerHighway = 4;

        gate.SetHighwayLevel(targetHighway, DiagnosticLevel.Trace);

        Assert.Equal(1, gate.HasOverrides);

        // Target highway is elevated to Trace
        Assert.True(gate.IsEnabled(DiagnosticLevel.Trace, targetHighway));
        Assert.True(gate.IsEnabled(DiagnosticLevel.Debug, targetHighway));
        Assert.True(gate.IsEnabled(DiagnosticLevel.Info, targetHighway));
        Assert.True(gate.IsEnabled(DiagnosticLevel.Warning, targetHighway));

        // Peer highway remains bounded by GlobalLevel (Warning)
        Assert.False(gate.IsEnabled(DiagnosticLevel.Trace, peerHighway));
        Assert.False(gate.IsEnabled(DiagnosticLevel.Debug, peerHighway));
        Assert.False(gate.IsEnabled(DiagnosticLevel.Info, peerHighway));
        Assert.True(gate.IsEnabled(DiagnosticLevel.Warning, peerHighway));
    }

    [Fact]
    public void SetHighwayLevel_RestrictsSpecificHighway_BelowGlobal()
    {
        DiagnosticGate gate = CreateGate(DiagnosticLevel.Debug);
        byte quietHighway = 7;

        gate.SetHighwayLevel(quietHighway, DiagnosticLevel.Error);

        Assert.Equal(1, gate.HasOverrides);

        // Quiet highway rejects Debug and Warning
        Assert.False(gate.IsEnabled(DiagnosticLevel.Debug, quietHighway));
        Assert.False(gate.IsEnabled(DiagnosticLevel.Info, quietHighway));
        Assert.False(gate.IsEnabled(DiagnosticLevel.Warning, quietHighway));
        Assert.True(gate.IsEnabled(DiagnosticLevel.Error, quietHighway));

        // Other highways still accept Debug
        Assert.True(gate.IsEnabled(DiagnosticLevel.Debug, highwayId: 0));
    }

    [Fact]
    public void ClearOverrides_SnapsAllHighwaysBackToGlobalFastPath()
    {
        DiagnosticGate gate = CreateGate(DiagnosticLevel.Warning);

        gate.SetHighwayLevel(1, DiagnosticLevel.Trace);
        gate.SetHighwayLevel(2, DiagnosticLevel.Debug);
        gate.SetHighwayLevel(61, DiagnosticLevel.Critical);

        Assert.Equal(1, gate.HasOverrides);
        Assert.True(gate.IsEnabled(DiagnosticLevel.Trace, 1));

        gate.ClearOverrides();

        Assert.Equal(0, gate.HasOverrides);

        // All highways revert to Warning
        Assert.False(gate.IsEnabled(DiagnosticLevel.Trace, 1));
        Assert.False(gate.IsEnabled(DiagnosticLevel.Debug, 2));
        Assert.True(gate.IsEnabled(DiagnosticLevel.Warning, 1));
        Assert.True(gate.IsEnabled(DiagnosticLevel.Warning, 61));
    }

    [Theory]
    [InlineData(62)]
    [InlineData(63)]
    [InlineData(128)]
    [InlineData(DiagnosticGate.OutOfBandHighway)] // 255
    public void OutOfBoundsHighway_SafelyFallsBackToGlobalLevel(byte oobHighwayId)
    {
        DiagnosticGate gate = CreateGate(defaultLevel: DiagnosticLevel.Info);

        gate.SetHighwayLevel(oobHighwayId, DiagnosticLevel.Trace);

        Assert.True(gate.IsEnabled(DiagnosticLevel.Info, oobHighwayId));
        Assert.False(gate.IsEnabled(DiagnosticLevel.Debug, oobHighwayId));
        Assert.False(gate.IsEnabled(DiagnosticLevel.Trace, oobHighwayId));
    }

    // ---------------------------------------------------------------------------
    // Multi-threaded tests: Methods are standard safe async methods
    // ---------------------------------------------------------------------------

    [Fact]
    public async Task SetGlobalLevel_MutatesPinnedMemory_AcrossThreadsWithoutLocks()
    {
        IntPtr gateHandle = AllocGate();
        try
        {
            SetGateLevel(gateHandle, DiagnosticLevel.Off);

            using var startSignal = new ManualResetEventSlim(false);
            int threadSawChange = 0;

            Task readerTask = Task.Run(() =>
            {
                startSignal.Wait();

                var spin = new SpinWait();
                while (!IsGateLevelEnabled(gateHandle, DiagnosticLevel.Info, 0))
                {
                    spin.SpinOnce();
                }

                Volatile.Write(ref threadSawChange, 1);
            });

            // Trigger write
            SetGateLevel(gateHandle, DiagnosticLevel.Info);
            startSignal.Set();

            Task completedTask = await Task.WhenAny(
                readerTask,
                Task.Delay(TimeSpan.FromSeconds(2))
            );

            Assert.Same(readerTask, completedTask);
            Assert.Equal(1, Volatile.Read(ref threadSawChange));
        }
        finally
        {
            FreeGate(gateHandle);
        }
    }

    [Fact]
    public async Task ConcurrentReadersAndWriters_DoNotCorruptState()
    {
        IntPtr gateHandle = AllocGate();
        try
        {
            SetGateLevel(gateHandle, DiagnosticLevel.Info);

            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            CancellationToken token = cts.Token;

            Task writerTask = Task.Run(() =>
            {
                byte level = 1;
                while (!token.IsCancellationRequested)
                {
                    SetGateLevel(gateHandle, (DiagnosticLevel)((level % 6) + 1));
                    SetGateHighwayLevel(gateHandle, 5, (DiagnosticLevel)(((level + 1) % 6) + 1));
                    if ((level & 15) == 0)
                    {
                        ClearGateOverrides(gateHandle);
                    }
                    level++;
                }
            });

            var readerTasks = new Task[4];
            for (int i = 0; i < readerTasks.Length; i++)
            {
                byte hwy = (byte)(i * 2);
                readerTasks[i] = Task.Run(() =>
                {
                    while (!token.IsCancellationRequested)
                    {
                        _ = IsGateLevelEnabled(gateHandle, DiagnosticLevel.Warning, hwy);
                        _ = IsGateLevelEnabled(gateHandle, DiagnosticLevel.Trace, 5);
                    }
                });
            }

            var allTasks = new Task[5];
            allTasks[0] = writerTask;
            Array.Copy(readerTasks, 0, allTasks, 1, 4);

            await Task.WhenAll(allTasks);
        }
        finally
        {
            FreeGate(gateHandle);
        }
    }

    // ---------------------------------------------------------------------------
    // Unmanaged Helpers (Isolates pointer operations away from async/await)
    // ---------------------------------------------------------------------------

    private static unsafe IntPtr AllocGate()
    {
        return (IntPtr)NativeMemory.AllocZeroed((nuint)sizeof(DiagnosticGate));
    }

    private static unsafe void FreeGate(IntPtr handle)
    {
        NativeMemory.Free((void*)handle);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe void SetGateLevel(IntPtr handle, DiagnosticLevel level)
    {
        ((DiagnosticGate*)handle)->SetGlobalLevel(level);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe void SetGateHighwayLevel(
        IntPtr handle,
        byte highwayId,
        DiagnosticLevel level
    )
    {
        ((DiagnosticGate*)handle)->SetHighwayLevel(highwayId, level);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe void ClearGateOverrides(IntPtr handle)
    {
        ((DiagnosticGate*)handle)->ClearOverrides();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe bool IsGateLevelEnabled(
        IntPtr handle,
        DiagnosticLevel level,
        byte highwayId
    )
    {
        return ((DiagnosticGate*)handle)->IsEnabled(level, highwayId);
    }
}
