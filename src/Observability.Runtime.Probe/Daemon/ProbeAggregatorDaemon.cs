using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Memory.Collections.BoundedMpsc;
using Memory.Collections.Spsc;
using Memory.Layout;
using Observability.Core.Events;
using Observability.Core.Metrics;
using Observability.Core.Protocol;
using Observability.Probe.Primitives;
using Observability.Probe.Primitives.Metric;
using Observability.Runtime.Probe.Hosting;
using Observability.Runtime.Probe.Sinks;
using Platform.Diagnostics;
using Platform.Threading;
using Platform.Time;

namespace Observability.Runtime.Probe.Daemon;

public sealed unsafe class ProbeAggregatorDaemon : IDisposable
{
    private const int _cacheAlignmentBytes = 128;

    private readonly ProbeHostOptions _options;
    private readonly DiagnosticGate* _gate;
    private readonly UnmanagedObservabilityBatchSink _eventBatchSink;
    private readonly UnmanagedObservabilityBatchSink _metricBatchSink;
    private readonly UnmanagedFlushSink _flushSink;

    private readonly SpscRing<EventEnvelope>[] _highwayRings;
    private readonly BoundedMpscRing<EventEnvelope> _outOfBandRing;
    private readonly NativeBoundedMpscRing<EventEnvelope>* _nativeOobRing;
    private readonly LeasedMetricSlotRegistry _registry;

    private UnmanagedPage _scratchpadPage;
    private readonly ObservabilityBatchHeader* _envelopeHeaderPtr;
    private readonly EventEnvelope* _envelopeScratchpad;
    private readonly ObservabilityBatchHeader* _metricHeaderPtr;
    private readonly MetricSnapshotFrame* _metricScratchpad;
    private readonly uint* _lastObservedSequences;

    private MetricSnapshotSlot* _daemonMetricSlot;
    private ulong _totalSweeps;
    private ulong _totalEnvelopesDrained;
    private ulong _totalMetricsDrained;
    private uint _lastSweepDurationNs;
    private uint _maxSweepDurationNs;

    // Timed, interruptible parking primitive (No Thread.Sleep, No Thread.Interrupt)
    private readonly ThreadParker _parker = new();

    private readonly Thread _daemonThread;
    private int _started;
    private int _isRunning;
    private int _isDisposed;

    public DiagnosticGate* Gate => _gate;

    public ProbeAggregatorDaemon(
        DiagnosticGate* gate,
        UnmanagedObservabilityBatchSink eventBatchSink,
        UnmanagedObservabilityBatchSink metricBatchSink,
        UnmanagedFlushSink flushSink,
        SpscRing<EventEnvelope>[] highwayRings,
        BoundedMpscRing<EventEnvelope> outOfBandRing,
        LeasedMetricSlotRegistry registry,
        ProbeHostOptions options
    )
    {
        options.Validate();
        _options = options;

        if (gate == null)
            throw new ArgumentNullException(
                nameof(gate),
                "Shared DiagnosticGate pointer cannot be null."
            );

        _gate = gate;
        _eventBatchSink = eventBatchSink;
        _metricBatchSink = metricBatchSink;
        _flushSink = flushSink;

        _highwayRings = highwayRings ?? throw new ArgumentNullException(nameof(highwayRings));
        _outOfBandRing = outOfBandRing ?? throw new ArgumentNullException(nameof(outOfBandRing));
        _nativeOobRing = _outOfBandRing.DangerousGetNativePointer();
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));

        int headerBytes = ObservabilityBatchHeader.HeaderSize;
        int envelopePayloadBytes = _options.MaxBatchEnvelopes * sizeof(EventEnvelope);
        int metricPayloadBytes = _options.MaxBatchMetrics * sizeof(MetricSnapshotFrame);
        int seqTrackingBytes = _registry.Capacity * sizeof(uint);

        // Scratchpad page size: (Header + Payload) * 2 + seq tracking + 128B cache line alignment safety margins
        int totalScratchpadBytes =
            headerBytes
            + envelopePayloadBytes
            + headerBytes
            + metricPayloadBytes
            + seqTrackingBytes
            + _cacheAlignmentBytes * 2;

        _scratchpadPage = new UnmanagedPage(totalScratchpadBytes);

        byte* envelopeBlock = (byte*)
            _scratchpadPage.Carve(headerBytes + envelopePayloadBytes, alignmentRequirements: 64);
        _envelopeHeaderPtr = (ObservabilityBatchHeader*)envelopeBlock;
        _envelopeScratchpad = (EventEnvelope*)(envelopeBlock + headerBytes);

        byte* metricBlock = (byte*)
            _scratchpadPage.Carve(headerBytes + metricPayloadBytes, alignmentRequirements: 64);
        _metricHeaderPtr = (ObservabilityBatchHeader*)metricBlock;
        _metricScratchpad = (MetricSnapshotFrame*)(metricBlock + headerBytes);

        _lastObservedSequences = (uint*)
            _scratchpadPage.Carve(seqTrackingBytes, alignmentRequirements: 64);
        Unsafe.InitBlockUnaligned(_lastObservedSequences, 0, (uint)seqTrackingBytes);

        if (_options.EnableDaemonMetrics)
        {
            _daemonMetricSlot = _registry.LeaseSlot<ProbeDaemonMetric>(
                nodeId: _options.NodeId,
                highwayId: DiagnosticGate.OutOfBandHighway
            );
        }

        // Configure a daemon thread using options
        _daemonThread = new Thread(RunLoop)
        {
            Name = $"obs-pag-n{_options.NodeId}",
            IsBackground = true,
            Priority = _options.DaemonThreadPriority,
        };
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(
            Volatile.Read(ref _isDisposed) != 0,
            nameof(ProbeAggregatorDaemon)
        );

        if (Interlocked.Exchange(ref _started, 1) != 0)
            return;

        Volatile.Write(ref _isRunning, 1);
        _daemonThread.Start();
    }

    private void RunLoop()
    {
        int maxEnvelopes = _options.MaxBatchEnvelopes;
        int maxMetrics = _options.MaxBatchMetrics;
        int flushIntervalMs = _options.FlushIntervalMs > 0 ? _options.FlushIntervalMs : 10;
        var envelopeSpan = new Span<EventEnvelope>(_envelopeScratchpad, maxEnvelopes);

        try
        {
            while (Volatile.Read(ref _isRunning) == 1)
            {
                _totalSweeps++;
                long sweepStartNs = GetCurrentTimeNs();
                bool hadWork = false;

                // Phase 1: Drain telemetry envelopes from rings
                int drainedEnvelopes = DrainHighwayRings(envelopeSpan, maxEnvelopes);
                if (drainedEnvelopes > 0)
                {
                    hadWork = true;
                    _totalEnvelopesDrained += (ulong)drainedEnvelopes;
                }

                bool isHeartbeatSweep =
                    _options.MetricHeartbeatIntervalSweeps > 0
                    && (_totalSweeps % (ulong)_options.MetricHeartbeatIntervalSweeps) == 0;

                // Update daemon metric slot on first sweep, on heartbeat cadence, or if work occurred
                if (_daemonMetricSlot != null && (_totalSweeps == 1 || isHeartbeatSweep || hadWork))
                {
                    UpdateDaemonMetricSlot();
                }

                // Phase 2: Sweep metrics Seqlock slots with smart change detection
                int drainedMetrics = SweepMetricsSlab(maxMetrics, isHeartbeatSweep);
                if (drainedMetrics > 0)
                {
                    hadWork = true;
                    _totalMetricsDrained += (ulong)drainedMetrics;
                }

                // Phase 3: Flush transport if events or metrics were emitted
                if (hadWork)
                {
                    _flushSink.Flush();
                }

                // Track sweep telemetry
                long durationNs = GetCurrentTimeNs() - sweepStartNs;
                uint sweepDuration = (uint)Math.Clamp(durationNs, 0, uint.MaxValue);
                _lastSweepDurationNs = sweepDuration;
                if (sweepDuration > _maxSweepDurationNs)
                {
                    _maxSweepDurationNs = sweepDuration;
                }

                // Timed Park: sleep until next cadence tick OR emergency wake-up / shutdown
                // Zero CPU burn, zero Thread.Sleep, zero Thread.Interrupt risk.
                _parker.Park(flushIntervalMs);
            }
        }
        catch (Exception ex)
        {
            // Surface the root cause before the process is torn down.
            Console.Error.WriteLine($"[Observability] Aggregator exception: {ex}");
            NativeDiagnostics.FailFast(
                "[Observability] FATAL: Aggregator daemon crashed unexpectedly during active sweep loop. Terminating process.\n"u8
            );
        }
        finally
        {
            // Terminal pass: drain any frames committed during host shutdown
            ExecuteTerminalDrain(envelopeSpan, maxEnvelopes, maxMetrics);
        }
    }

    private void ExecuteTerminalDrain(
        Span<EventEnvelope> envelopeSpan,
        int maxEnvelopes,
        int maxMetrics
    )
    {
        try
        {
            bool finalWork = false;
            int finalEnvelopes = DrainHighwayRings(envelopeSpan, maxEnvelopes);
            if (finalEnvelopes > 0)
            {
                finalWork = true;
                _totalEnvelopesDrained += (ulong)finalEnvelopes;
            }

            int finalMetrics = SweepMetricsSlab(maxMetrics, isHeartbeatSweep: true);
            if (finalMetrics > 0)
            {
                finalWork = true;
                _totalMetricsDrained += (ulong)finalMetrics;
            }

            if (_daemonMetricSlot != null)
            {
                UpdateDaemonMetricSlot();
            }

            if (finalWork)
            {
                _flushSink.Flush();
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[Observability] Terminal drain exception: {ex}");
            NativeDiagnostics.FailFast(
                "[Observability] FATAL: Aggregator daemon crashed during terminal drain sweep. Terminating process.\n"u8
            );
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private long GetCurrentTimeNs() => PlatformClock.NowNs(&_gate->Clock);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void UpdateDaemonMetricSlot()
    {
        if (_daemonMetricSlot == null)
            return;

        var metric = new ProbeDaemonMetric
        {
            TotalSweeps = _totalSweeps,
            TotalEnvelopesDrained = _totalEnvelopesDrained,
            TotalMetricsDrained = _totalMetricsDrained,
            LastSweepDurationNs = _lastSweepDurationNs,
            MaxSweepDurationNs = _maxSweepDurationNs,
            ActiveMetricSlots = (ushort)_registry.ActiveSlots,
            RegistryHighWaterMark = (ushort)_registry.HighWaterMark,
            HighwayRingCount = (ushort)_highwayRings.Length,
            Reserved = 0,
        };

        _daemonMetricSlot->Write(in metric, GetCurrentTimeNs());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int DrainHighwayRings(Span<EventEnvelope> envelopeSpan, int maxEnvelopes)
    {
        int totalEnvelopes = 0;
        int totalDrained = 0;

        for (int i = 0; i < _highwayRings.Length; i++)
        {
            var ring = _highwayRings[i];
            int remainingCapacity = maxEnvelopes - totalEnvelopes;

            if (remainingCapacity <= 0)
            {
                EmitBatchedEvents(totalEnvelopes);
                totalDrained += totalEnvelopes;
                totalEnvelopes = 0;
                remainingCapacity = maxEnvelopes;
            }

            int drained = ring.Drain(envelopeSpan.Slice(totalEnvelopes, remainingCapacity));
            if (drained > 0)
            {
                totalEnvelopes += drained;
            }
        }

        int oobCapacity = maxEnvelopes - totalEnvelopes;
        if (oobCapacity <= 0)
        {
            EmitBatchedEvents(totalEnvelopes);
            totalDrained += totalEnvelopes;
            totalEnvelopes = 0;
            oobCapacity = maxEnvelopes;
        }

        var consumer = new EnvelopeBatchConsumer(_envelopeScratchpad + totalEnvelopes, oobCapacity);
        int oobDrained = _nativeOobRing->DrainBatch(ref consumer, oobCapacity);

        if (oobDrained > 0)
        {
            totalEnvelopes += oobDrained;
        }

        if (totalEnvelopes > 0)
        {
            EmitBatchedEvents(totalEnvelopes);
            totalDrained += totalEnvelopes;
        }

        return totalDrained;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void EmitBatchedEvents(int count)
    {
        *_envelopeHeaderPtr = new ObservabilityBatchHeader(ObservabilityKind.Events, (ushort)count);

        int totalWireBytes = ObservabilityBatchHeader.HeaderSize + (count * sizeof(EventEnvelope));
        _eventBatchSink.Emit((byte*)_envelopeHeaderPtr, totalWireBytes);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int SweepMetricsSlab(int maxMetrics, bool isHeartbeatSweep = false)
    {
        int limit = _registry.HighWaterMark;
        MetricSnapshotSlot* baseSlab = _registry.BasePointer;

        if (limit <= 0)
            return 0;

        int totalSwept = 0;
        int metricBatchCount = 0;

        for (int i = 0; i < limit; i++)
        {
            MetricSnapshotSlot* slot = baseSlab + i;
            byte flags = Volatile.Read(ref slot->Flags);

            // Accept both Active (1) and Draining (2) slots; skip Inactive (0)
            if ((flags & ((byte)MetricSlotFlags.Active | (byte)MetricSlotFlags.Draining)) == 0)
            {
                _lastObservedSequences[i] = 0;
                continue;
            }

            if (slot->MetricTypeId == 0 || slot->LastUpdatedNs == 0)
                continue;

            bool isDraining = (flags & (byte)MetricSlotFlags.Draining) != 0;

            // Seqlock BeginRead
            uint seq = slot->BeginRead();

            // If a writer is mid-mutation (odd sequence)
            if ((seq & 1) != 0)
            {
                // If the slot is draining and stuck in an odd sequence, the domain entity
                // exited mid-write or crashed. Finalize to prevent unmanaged slot leak.
                if (isDraining)
                {
                    _registry.FinalizeReclamation(i);
                    _lastObservedSequences[i] = 0;
                }
                continue;
            }

            // Smart emission: if active and sequence hasn't mutated and not a heartbeat tick, skip!
            if (!isDraining && !isHeartbeatSweep && seq == _lastObservedSequences[i])
            {
                continue;
            }

            MetricSnapshotFrame* dest = _metricScratchpad + metricBatchCount;

            dest->TimestampNs = slot->LastUpdatedNs;
            dest->MetricTypeId = slot->MetricTypeId;
            dest->NodeId = slot->NodeId;
            dest->HighwayId = slot->HighwayId;
            dest->PayloadSize = (byte)slot->PayloadSize;

            Unsafe.CopyBlockUnaligned(
                dest->Payload,
                slot->GetPayloadPtr(),
                MetricSnapshotFrame.MaxPayloadSize
            );

            // Validate read consistency against concurrent writer interference
            if (slot->ValidateRead(seq))
            {
                metricBatchCount++;
                totalSwept++;
                _lastObservedSequences[i] = seq;

                // Domain signaled teardown, daemon captured the final snapshot-> recycle slot now
                if (isDraining)
                {
                    _registry.FinalizeReclamation(i);
                    _lastObservedSequences[i] = 0;
                }

                if (metricBatchCount >= maxMetrics)
                {
                    EmitBatchedMetrics(metricBatchCount);
                    metricBatchCount = 0;
                }
            }
            else if (isDraining)
            {
                // Reader consistency check failed during teardown, but a domain writer is dead.
                // Discard corrupted frame and finalize to guarantee zero memory leaks.
                _registry.FinalizeReclamation(i);
                _lastObservedSequences[i] = 0;
            }
        }

        if (metricBatchCount > 0)
        {
            EmitBatchedMetrics(metricBatchCount);
        }

        return totalSwept;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void EmitBatchedMetrics(int count)
    {
        *_metricHeaderPtr = new ObservabilityBatchHeader(ObservabilityKind.Metrics, (ushort)count);
        int totalWireBytes =
            ObservabilityBatchHeader.HeaderSize + (count * sizeof(MetricSnapshotFrame));
        _metricBatchSink.Emit((byte*)_metricHeaderPtr, totalWireBytes);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0)
            return;

        // Signal stop
        Volatile.Write(ref _isRunning, 0);

        // Wake daemon immediately from park state
        _parker.Unpark();

        if (Volatile.Read(ref _started) == 1)
        {
            if (!_daemonThread.Join(TimeSpan.FromMilliseconds(_options.ShutdownTimeoutMs)))
            {
                NativeDiagnostics.FailFast(
                    "[Probe] FATAL: Aggregator daemon failed to exit within configured shutdown timeout.\n"u8
                );
            }
        }

        _parker.Dispose();

        if (_daemonMetricSlot != null)
        {
            int idx = (int)(_daemonMetricSlot - _registry.BasePointer);
            _registry.TryMarkForReclamation(idx);
            _registry.FinalizeReclamation(idx);
            _daemonMetricSlot = null;
        }

        _scratchpadPage.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EnvelopeBatchConsumer(EventEnvelope* dest, int maxCount)
        : IValueConsumer<EventEnvelope>
    {
        private int _count = 0;
        public readonly int Count => _count;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Consume(in EventEnvelope value)
        {
            if (_count >= maxCount)
                return false;

            dest[_count++] = value;
            return true;
        }
    }
}
