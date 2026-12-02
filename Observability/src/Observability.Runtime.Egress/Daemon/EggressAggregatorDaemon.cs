using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Memory.Collections.Spsc;
using Observability.Core.Egress;
using Observability.Runtime.Egress.Drivers;
using Observability.Runtime.Egress.Engine;
using Observability.Runtime.Egress.Hosting;
using Platform.CorePinning;
using Platform.Diagnostics;
using Platform.Threading;
using Platform.Time;
using Platform.Timer;

namespace Observability.Runtime.Egress.Daemon;

public sealed unsafe class EgressAggregatorDaemon : IDisposable
{
    private const int _chunkSize = 256;
    private const uint _saturationThresholdBps = 8500; // 85.00% fill triggers RingSaturated
    private const uint _hysteresisBandBps = 1000; // 10.00% hysteresis band

    // Geared loop thresholds
    private const int WarmSpinIterations = 64;
    private const int YieldIterations = 16;

    private readonly EgressDriverRegistry _registry;
    private readonly NativeSpscRing<EgressWireBatch>*[] _inboundRings;
    private readonly EgressDaemonMetrics* _metricsSlot;
    private readonly DaemonDiagnosticLog _diagnosticLog;
    private readonly EgressHostOptions _options;
    private readonly PlatformClockBlock* _clock;
    private readonly Thread _workerThread;

    private readonly ThreadParker _parker = new();
    private volatile int _isRunning;
    private int _isDisposed;
    private bool _wasSaturated;

    public NativeThreadParkerHandle WakeHandle => _parker.NativeHandle;
    public ushort NodeId => _options.NodeId;
    public bool IsRunning => Volatile.Read(ref _isRunning) == 1;

    public EgressAggregatorDaemon(
        EgressDriverRegistry registry,
        NativeSpscRing<EgressWireBatch>*[] inboundRings,
        EgressDaemonMetrics* metricsSlot,
        DaemonDiagnosticLog diagnosticLog,
        EgressHostOptions options,
        PlatformClockBlock* clock = null
    )
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _inboundRings = inboundRings ?? throw new ArgumentNullException(nameof(inboundRings));
        _metricsSlot = metricsSlot;
        _diagnosticLog = diagnosticLog ?? throw new ArgumentNullException(nameof(diagnosticLog));
        _options = options;
        _options.Validate();
        _clock = clock;

        _registry.BindTelemetry(_metricsSlot, _diagnosticLog);

        _workerThread = new Thread(WorkerLoop)
        {
            Name = $"obs-eag-n{_options.NodeId}",
            IsBackground = true,
            Priority = _options.ThreadPriority,
        };
    }

    public void Start()
    {
        if (Volatile.Read(ref _isDisposed) != 0)
            ThrowDisposed();

        if (Interlocked.CompareExchange(ref _isRunning, 1, 0) != 0)
            return;

        _diagnosticLog.Append(DaemonEventKind.DaemonStarted, epoch: _registry.CurrentEpoch);
        _workerThread.Start();
    }

    private void WorkerLoop()
    {
        if (_options.Affinity.Mode == AffinityMode.DedicatedCore)
        {
            ThreadAffinityUtility.PinCurrentThreadToCore(_options.Affinity.TargetCore);
        }

        using var timerScope = new HighResolutionTimerScope(1);

        // Signal that an active sweeper is advancing registry epochs
        _registry.EnterSweeper();

        try
        {
            long lastFlushTimestamp = Stopwatch.GetTimestamp();
            long flushIntervalTicks =
                _options.FlushIntervalMs > 0
                    ? _options.FlushIntervalMs * Stopwatch.Frequency / 1000
                    : 0;

            byte* rawStack = stackalloc byte[(_chunkSize * sizeof(EgressWireBatch)) + 64];
            var scratchpad = (EgressWireBatch*)(((nuint)rawStack + 63) & ~((nuint)63));
            var drainSpan = new Span<EgressWireBatch>(scratchpad, _chunkSize);

            if (_metricsSlot != null)
            {
                _metricsSlot->NodeId = _options.NodeId;
                _metricsSlot->ActiveRingCount = (uint)_inboundRings.Length;
                _metricsSlot->Flags = (ushort)EgressDaemonFlags.Running;
            }

            int idleCycles = 0;

            while (Volatile.Read(ref _isRunning) == 1)
            {
                long sweepStart = Stopwatch.GetTimestamp();

                _registry.AdvanceEpoch();

                int totalBatchesDrained = SweepAllRings(
                    drainSpan,
                    out ulong bytesDrainedThisSweep,
                    out uint maxRingFillBps
                );

                long now = Stopwatch.GetTimestamp();
                long sweepDuration = now - sweepStart;

                // Monitor saturation edge transitions
                HandleSaturationDiagnostics(maxRingFillBps);

                // Driver Flush Evaluation
                bool isTimeForFlush =
                    flushIntervalTicks > 0 && (now - lastFlushTimestamp) >= flushIntervalTicks;
                bool shouldFlush =
                    (flushIntervalTicks == 0 && totalBatchesDrained > 0) || isTimeForFlush;

                long flushDuration = 0;
                if (shouldFlush)
                {
                    long flushStart = Stopwatch.GetTimestamp();
                    _registry.FlushAll();
                    now = Stopwatch.GetTimestamp();
                    flushDuration = now - flushStart;
                    lastFlushTimestamp = now;

                    _diagnosticLog.Append(
                        DaemonEventKind.DriverFlushed,
                        contextData: (uint)(flushDuration * 1_000_000 / Stopwatch.Frequency),
                        epoch: _registry.CurrentEpoch
                    );
                }

                // Seqlock Metrics Commit
                if (_metricsSlot != null)
                {
                    CommitMetricsSnapshot(
                        totalBatchesDrained,
                        bytesDrainedThisSweep,
                        maxRingFillBps,
                        sweepDuration,
                        flushDuration,
                        shouldFlush
                    );
                }

                // -------------------------------------------------------------
                // 3-Gear Backoff & Deadline-Aware Parking
                // -------------------------------------------------------------
                if (totalBatchesDrained > 0)
                {
                    // Gear 0: Active work drained — zero delay, loop immediately
                    idleCycles = 0;
                    continue;
                }

                idleCycles++;

                if (idleCycles <= WarmSpinIterations)
                {
                    // Gear 1: Low-latency PAUSE instruction (sub-microsecond spin)
                    Thread.SpinWait(8);
                }
                else if (idleCycles <= WarmSpinIterations + YieldIterations)
                {
                    // Gear 2: Yield execution quantum to SMT sibling cores
                    Thread.Yield();
                }
                else
                {
                    // Gear 3: Calculate remaining time until next scheduled driver flush
                    int parkTimeoutMs = CalculateRemainingFlushTimeoutMs(
                        now,
                        lastFlushTimestamp,
                        flushIntervalTicks
                    );

                    _parker.Park(parkTimeoutMs);
                    idleCycles = 0;
                }
            }

            ExecuteTerminalDrain(drainSpan);
        }
        catch (Exception ex)
        {
            _diagnosticLog.Append(
                DaemonEventKind.DaemonStopped,
                errorCode: ex.HResult,
                epoch: _registry.CurrentEpoch
            );
            NativeDiagnostics.FailFast(
                "[Observability] FATAL: Aggregator daemon crashed unexpectedly. Terminating process.\n"u8
            );
        }
        finally
        {
            _registry.ExitSweeper();
            _diagnosticLog.Append(DaemonEventKind.DaemonStopped, epoch: _registry.CurrentEpoch);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int CalculateRemainingFlushTimeoutMs(
        long now,
        long lastFlushTimestamp,
        long flushIntervalTicks
    )
    {
        if (flushIntervalTicks == 0)
            return 10; // Default safety cadence if continuous flushing is enabled

        long elapsedTicks = now - lastFlushTimestamp;
        if (elapsedTicks >= flushIntervalTicks)
            return 1; // Flush is already due

        long remainingTicks = flushIntervalTicks - elapsedTicks;
        int remainingMs = (int)(remainingTicks * 1000 / Stopwatch.Frequency);
        return Math.Max(1, remainingMs);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void CommitMetricsSnapshot(
        int totalBatchesDrained,
        ulong bytesDrainedThisSweep,
        uint maxRingFillBps,
        long sweepDuration,
        long flushDuration,
        bool didFlush
    )
    {
        Volatile.Write(ref _metricsSlot->Version, _metricsSlot->Version + 1);

        _metricsSlot->TotalBatchesDrained += (ulong)totalBatchesDrained;
        _metricsSlot->TotalBytesDrained += bytesDrainedThisSweep;
        _metricsSlot->LastSweepTimestampTicks = PlatformClock.NowNs(_clock);
        _metricsSlot->LastSweepDurationTicks = sweepDuration;

        if (maxRingFillBps > _metricsSlot->MaxRingFillBps)
        {
            _metricsSlot->MaxRingFillBps = maxRingFillBps;
        }

        _metricsSlot->CurrentEpoch = _registry.CurrentEpoch;

        ushort flags = (ushort)EgressDaemonFlags.Running;
        if (maxRingFillBps >= _saturationThresholdBps)
            flags |= (ushort)EgressDaemonFlags.RingSaturated;
        if (_metricsSlot->DriverErrorsTotal > 0)
            flags |= (ushort)EgressDaemonFlags.DriverDegraded;
        _metricsSlot->Flags = flags;

        if (totalBatchesDrained == 0)
        {
            _metricsSlot->TotalIdleSweeps++;
        }

        if (didFlush)
        {
            _metricsSlot->TotalFlushes++;
            _metricsSlot->LastFlushDurationTicks = flushDuration;
            if (flushDuration > _metricsSlot->PeakFlushDurationTicks)
            {
                _metricsSlot->PeakFlushDurationTicks = flushDuration;
            }
        }

        Volatile.Write(ref _metricsSlot->Version, _metricsSlot->Version + 1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int SweepAllRings(
        Span<EgressWireBatch> drainSpan,
        out ulong bytesProcessed,
        out uint maxRingFillBps
    )
    {
        int totalProcessed = 0;
        bytesProcessed = 0;
        maxRingFillBps = 0;

        // Phase 1: Snapshot ring fill ratios before draining
        for (int i = 0; i < _inboundRings.Length; i++)
        {
            NativeSpscRing<EgressWireBatch>* ring = _inboundRings[i];
            if (ring == null)
                continue;

            // Sample ring fill ratio in basis points (0..10000 = 0.00%..100.00%)
            uint ringCapacity = (uint)ring->Capacity;
            if (ringCapacity > 0)
            {
                uint count = (uint)ring->Count;
                // Clamp count to capacity in case of transient non-atomic read skew
                if (count > ringCapacity)
                    count = ringCapacity;

                uint fillBps = (uint)(count * 10000UL / ringCapacity);
                if (fillBps > maxRingFillBps)
                {
                    maxRingFillBps = fillBps;
                }
            }
        }

        // Phase 2: Drain all rings
        for (int i = 0; i < _inboundRings.Length; i++)
        {
            NativeSpscRing<EgressWireBatch>* ring = _inboundRings[i];
            if (ring == null)
                continue;

            int drained;
            while ((drained = ring->Drain(drainSpan)) > 0)
            {
                totalProcessed += drained;
                for (int j = 0; j < drained; j++)
                {
                    ref readonly var batch = ref drainSpan[j];
                    bytesProcessed += (ulong)batch.Length;

                    BatchDispatcher.IngestWireBatch(_registry, batch.Ptr, batch.Length);
                }
            }
        }

        return totalProcessed;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void HandleSaturationDiagnostics(uint maxRingFillBps)
    {
        if (maxRingFillBps >= _saturationThresholdBps)
        {
            if (!_wasSaturated)
            {
                _wasSaturated = true;
                _diagnosticLog.Append(
                    DaemonEventKind.RingSaturated,
                    contextData: maxRingFillBps,
                    epoch: _registry.CurrentEpoch
                );
            }
        }
        else
        {
            uint clearThreshold = _saturationThresholdBps - _hysteresisBandBps;

            if (maxRingFillBps < clearThreshold)
            {
                _wasSaturated = false;
            }
        }
    }

    private void ExecuteTerminalDrain(Span<EgressWireBatch> drainSpan)
    {
        _registry.AdvanceEpoch();
        int terminalBatches = SweepAllRings(
            drainSpan,
            out ulong termBytes,
            out uint terminalFillBps
        );

        long termFlushStart = Stopwatch.GetTimestamp();
        _registry.FlushAll();
        long termFlushDuration = Stopwatch.GetTimestamp() - termFlushStart;

        _diagnosticLog.Append(
            DaemonEventKind.DriverFlushed,
            contextData: (uint)(termFlushDuration * 1_000_000 / Stopwatch.Frequency),
            epoch: _registry.CurrentEpoch
        );
        _registry.AdvanceEpoch();

        if (_metricsSlot != null)
        {
            Volatile.Write(ref _metricsSlot->Version, _metricsSlot->Version + 1);
            _metricsSlot->TotalBatchesDrained += (ulong)terminalBatches;
            _metricsSlot->TotalBytesDrained += termBytes;
            _metricsSlot->LastSweepTimestampTicks = PlatformClock.NowNs(_clock);
            _metricsSlot->TotalFlushes++;
            _metricsSlot->LastFlushDurationTicks = termFlushDuration;

            if (terminalFillBps > _metricsSlot->MaxRingFillBps)
            {
                _metricsSlot->MaxRingFillBps = terminalFillBps;
            }

            _metricsSlot->CurrentEpoch = _registry.CurrentEpoch;
            _metricsSlot->Flags = 0;
            Volatile.Write(ref _metricsSlot->Version, _metricsSlot->Version + 1);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0)
            return;

        if (Interlocked.Exchange(ref _isRunning, 0) == 1)
        {
            // Immediate, zero-exception wakeup from Gear 3 Park
            _parker.Unpark();

            if (!_workerThread.Join(TimeSpan.FromSeconds(3)))
            {
                NativeDiagnostics.FailFast(
                    "[Observability] FATAL: Daemon worker thread failed to exit within 3s. Forcing abort to prevent SIGSEGV.\n"u8
                );
            }
        }

        _parker.Dispose();
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowDisposed() =>
        throw new ObjectDisposedException(nameof(EgressAggregatorDaemon));
}
