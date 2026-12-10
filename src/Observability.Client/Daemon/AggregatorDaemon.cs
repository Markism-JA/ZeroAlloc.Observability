using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Memory.Collections.MirroredMpsc;
using Memory.Collections.MirroredSpsc;
using Observability.Client.Events;
using Observability.Client.Hosting;
using Observability.Client.Metrics;
using Observability.Client.Sinks;
using Platform.Client.Threading;

namespace Observability.Client.Daemon;

public sealed unsafe class ClientAggregatorDaemon : IDisposable
{
    private readonly ClientProbeHostOptions _options;
    private readonly NativeMirroredSpscRing*[] _highwayRings;
    private readonly NativeMirroredMpscRing* _oobRing;
    private readonly ClientMetricRegistry _metricRegistry;
    private readonly ClientSinkRegistry _sinkRegistry;

    private readonly ThreadParker _parker = new();
    private readonly Thread _daemonThread;
    private int _started;
    private int _isRunning;
    private int _isDisposed;

    private ulong _totalSweeps;
    private ulong _totalEventsDrained;

    public ulong TotalSweeps => Volatile.Read(ref _totalSweeps);
    public ulong TotalEventsDrained => Volatile.Read(ref _totalEventsDrained);
    public bool IsRunning => Volatile.Read(ref _isRunning) == 1;

    /// <summary>
    /// Gets the blittable unmanaged parker handle allowing external client producers
    /// or critical logging paths to wake the daemon across C-ABI trampolines.
    /// </summary>
    public ThreadParkerHandle WakeHandle => _parker.Handle;

    public ClientAggregatorDaemon(
        NativeMirroredSpscRing*[] highwayRings,
        NativeMirroredMpscRing* oobRing,
        ClientMetricRegistry metricRegistry,
        ClientSinkRegistry sinkRegistry,
        ClientProbeHostOptions options
    )
    {
        _options = options;
        _highwayRings = highwayRings ?? throw new ArgumentNullException(nameof(highwayRings));
        _oobRing = oobRing;
        _metricRegistry = metricRegistry ?? throw new ArgumentNullException(nameof(metricRegistry));
        _sinkRegistry = sinkRegistry ?? throw new ArgumentNullException(nameof(sinkRegistry));

        _daemonThread = new Thread(RunLoop)
        {
            Name = $"obs-daemon-n{_options.ClientId}",
            IsBackground = true,
            Priority = _options.DaemonThreadPriority,
        };
    }

    /// <summary>
    /// Starts the background aggregator daemon thread.
    /// </summary>
    public void Start()
    {
        if (Volatile.Read(ref _isDisposed) != 0)
            ThrowDisposed();

        if (Interlocked.Exchange(ref _started, 1) != 0)
            return;

        Volatile.Write(ref _isRunning, 1);
        _sinkRegistry.StartAll();
        _daemonThread.Start();
    }

    /// <summary>
    /// Executes a single synchronous drain sweep across all highway lanes and the out-of-band ring.
    /// Thread-safe for manual pump calls provided it is the sole consumer executing reads.
    /// </summary>
    /// <param name="maxBatchFrames">Maximum frames to drain per ring in this pass.</param>
    /// <returns>Total number of log event frames dispatched to sinks.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int SweepOnce(int maxBatchFrames)
    {
        _sinkRegistry.EnterSweeper();
        int totalDrained = 0;

        try
        {
            // Phase 1: Drain In-Band Highway SPSC Rings (Pinned Simulation / Net Lanes)
            for (int i = 0; i < _highwayRings.Length; i++)
            {
                NativeMirroredSpscRing* ring = _highwayRings[i];
                if (ring == null || ring->IsEmpty)
                    continue;

                using var batch = NativeMirroredSpscRing.BeginBatch(ring, maxBatchFrames);
                while (batch.TryReadNext(out BlockView view))
                {
                    DispatchFrame(view.Payload);
                    totalDrained++;
                }
            }

            // Phase 2: Drain Out-Of-Band MPSC Ring (Shared Worker Threads)
            if (_oobRing != null && !_oobRing->IsEmpty)
            {
                using var batch = NativeMirroredMpscRing.BeginBatch(_oobRing, maxBatchFrames);
                while (batch.TryReadNext(out BlockView view))
                {
                    DispatchFrame(view.Payload);
                    totalDrained++;
                }
            }

            // Phase 3: Flush Sinks if items were processed
            if (totalDrained > 0)
            {
                _sinkRegistry.FlushAll();
            }

            // Phase 4: Reclaim Draining Metric Slots
            ReclaimMetricSlots();
        }
        finally
        {
            _sinkRegistry.ExitSweeper();
            _sinkRegistry.AdvanceEpoch();
        }

        return totalDrained;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void DispatchFrame(byte* payload)
    {
        var header = (ClientEventWireHeader*)payload;
        byte* utf8Text = payload + sizeof(ClientEventWireHeader);
        int textLength = header->PayloadLength;

        _sinkRegistry.BroadcastFrame(header, utf8Text, textLength);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ReclaimMetricSlots()
    {
        int limit = _metricRegistry.HighWaterMark;
        MetricSnapshotSlot* baseSlab = _metricRegistry.BasePointer;

        for (int i = 0; i < limit; i++)
        {
            MetricSnapshotSlot* slot = baseSlab + i;

            if (Volatile.Read(ref slot->Flags) == (byte)MetricSlotFlags.Draining)
            {
                _metricRegistry.FinalizeReclamation(i);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool HasPendingEvents()
    {
        for (int i = 0; i < _highwayRings.Length; i++)
        {
            NativeMirroredSpscRing* ring = _highwayRings[i];
            if (ring != null && !ring->IsEmpty)
                return true;
        }

        return _oobRing != null && !_oobRing->IsEmpty;
    }

    private void RunLoop()
    {
        int batchLimit = _options.MaxBatchFrames;
        int flushIntervalMs = _options.FlushIntervalMs > 0 ? _options.FlushIntervalMs : 10;

        try
        {
            while (Volatile.Read(ref _isRunning) == 1)
            {
                _totalSweeps++;
                int drained = SweepOnce(batchLimit);

                if (drained > 0)
                {
                    _totalEventsDrained += (ulong)drained;

                    // If more frames remain in the rings, loop immediately instead of sleeping
                    if (HasPendingEvents())
                    {
                        continue;
                    }
                }

                // 1. Atomically arm the parker
                if (!_parker.TryArm())
                {
                    continue;
                }

                // 2. Safety check: ensure no frames arrived between sweep and arming
                if (HasPendingEvents())
                {
                    _parker.Disarm();
                    continue;
                }

                // 3. Quiescent sleep with watchdog timeout
                _parker.Park(flushIntervalMs);
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(
                $"[ClientAggregatorDaemon] Fatal exception in sweep loop: {ex}"
            );
        }
        finally
        {
            try
            {
                int terminalDrained = SweepOnce(batchLimit * 2);
                if (terminalDrained > 0)
                {
                    _totalEventsDrained += (ulong)terminalDrained;
                }
            }
            catch
            {
                // ignored
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0)
            return;

        Volatile.Write(ref _isRunning, 0);
        _parker.Unpark();

        if (Volatile.Read(ref _started) == 1)
        {
            if (!_daemonThread.Join(TimeSpan.FromMilliseconds(_options.ShutdownTimeoutMs)))
            {
                Console.Error.WriteLine(
                    "[ClientAggregatorDaemon] Daemon thread failed to join within timeout."
                );
            }
        }

        _parker.Dispose();
        _sinkRegistry.StopAll();
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowDisposed() =>
        throw new ObjectDisposedException(nameof(ClientAggregatorDaemon));
}
