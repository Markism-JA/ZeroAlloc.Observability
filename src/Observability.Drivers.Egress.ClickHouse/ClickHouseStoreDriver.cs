using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Memory.Collections.Spsc;
using Observability.Core.Egress;
using Observability.Core.Egress.Attributes;
using Observability.Core.Events;
using Observability.Core.Metrics;
using Observability.Core.Protocol;
using Observability.Runtime.Egress.Drivers;
using Platform.Diagnostics;
using Platform.Threading;

// ReSharper disable RedundantCast

namespace Observability.Drivers.Egress.ClickHouse;

[EgressDriver(
    driverTypeId: StaticDriverTypeId,
    name: "ClickHouse",
    description: "RowBinary HTTP streaming driver with partition-based memory slabs"
)]
[DriverCustomSlot(
    slot: DriverCustomSlotIndex.Custom0,
    name: "SlabsDropped",
    unit: "slabs",
    description: "Slabs dropped because the outbound SPSC ticket ring was saturated"
)]
[DriverCustomSlot(
    slot: DriverCustomSlotIndex.Custom1,
    name: "SocketErrors",
    unit: "errors",
    description: "TCP socket or HTTP non-200 failures encountered while streaming RowBinary payloads"
)]
[DriverCustomSlot(
    slot: DriverCustomSlotIndex.Custom2,
    name: "SlabsDispatched",
    unit: "slabs",
    description: "Slabs successfully written and flushed to the remote ClickHouse endpoint"
)]
[DriverError(
    errorCode: ClickHouseDriverErrors.NullContext,
    name: nameof(ClickHouseDriverErrors.NullContext),
    description: "Native state pointer was null in VTable callback"
)]
[DriverError(
    errorCode: ClickHouseDriverErrors.OutboundRingFull,
    name: nameof(ClickHouseDriverErrors.OutboundRingFull),
    description: "Internal outbound SPSC ring was saturated; backpressure dropped slab"
)]
[DriverError(
    errorCode: ClickHouseDriverErrors.SocketConnectFailed,
    name: nameof(ClickHouseDriverErrors.SocketConnectFailed),
    description: "TCP socket connection, DNS resolution, or TLS handshake to ClickHouse failed"
)]
[DriverError(
    errorCode: ClickHouseDriverErrors.NonSuccessStatusCode,
    name: nameof(ClickHouseDriverErrors.NonSuccessStatusCode),
    description: "ClickHouse HTTP endpoint returned a non-200 HTTP status code"
)]
[DriverError(
    errorCode: ClickHouseDriverErrors.SlabCorrupt,
    name: nameof(ClickHouseDriverErrors.SlabCorrupt),
    description: "Slab buffer bounds check failed or RowBinary payload was structurally corrupt"
)]
public sealed unsafe class ClickHouseStoreDriver : IDisposable
{
    public const ushort StaticDriverTypeId = 0x0002;
    private const int TableCapacity = 65_536;
    private static readonly nuint TableByteSize = (nuint)(
        TableCapacity * sizeof(ClickHouseMetricDescriptor)
    );

    // ReSharper disable once PrivateFieldCanBeConvertedToLocalVariable
    private readonly ClickHouseDriverOptions _options;
    private readonly ZeroAllocClickHouseSocket _socket;
    private readonly NativeSpscRing<BatchTicket>* _outboundRing;
    private readonly ClickHouseDriverNativeState* _nativeState;

    private readonly TablePartition* _eventPartition;
    private readonly TablePartition** _metricPartitions;
    private readonly int _metricPartitionCount;

    // Dedicated event-driven parker for the network worker
    private readonly ThreadParker _networkParker = new();

    private Thread? _networkThread;
    private CancellationTokenSource? _cts;
    private int _started; // 0 = stopped, 1 = started

    private DriverMetricWriter _writer;
    private bool _isDisposed;
    private EgressDriverRegistry? _registeredRegistry;
    private uint? _registeredSlot;

    public EgressDriverMetrics* Metrics => _writer.Pointer;

    public ClickHouseStoreDriver(
        ClickHouseDriverOptions options,
        delegate* <ClickHouseMetricDescriptor*, bool, bool, void> populateAction
    )
    {
        _options = options;
        _options.Validate();

        _socket = new ZeroAllocClickHouseSocket(options: options);
        _outboundRing = NativeSpscRing<BatchTicket>.Allocate(capacity: options.QueueCapacity);

        _nativeState = (ClickHouseDriverNativeState*)
            NativeMemory.AlignedAlloc(
                byteCount: (nuint)sizeof(ClickHouseDriverNativeState),
                alignment: 64
            );
        NativeMemory.Clear(
            ptr: _nativeState,
            byteCount: (nuint)sizeof(ClickHouseDriverNativeState)
        );

        _nativeState->MetricLut = (ClickHouseMetricDescriptor*)
            NativeMemory.AlignedAlloc(byteCount: TableByteSize, alignment: 64);
        NativeMemory.Clear(ptr: _nativeState->MetricLut, byteCount: TableByteSize);

        _nativeState->NetworkWakeHandle = _networkParker.NativeHandle;

        if (populateAction != null)
        {
            populateAction(
                _nativeState->MetricLut,
                _options.AsyncInsert,
                _options.WaitForAsyncInsert
            );
        }

        string eventsPath = ClickHouseEgressQueries.BuildHttpIngestPath(
            insertQuery: ClickHouseEgressQueries.InsertEvents,
            asyncInsert: _options.AsyncInsert,
            deduplicationToken: null,
            waitForAsyncInsert: _options.WaitForAsyncInsert
        );
        byte[] eventsPathBytes = System.Text.Encoding.UTF8.GetBytes(s: eventsPath);

        byte* pEventPath = (byte*)NativeMemory.Alloc(byteCount: (nuint)eventsPathBytes.Length + 1);
        fixed (byte* p = eventsPathBytes)
        {
            Unsafe.CopyBlockUnaligned(
                destination: pEventPath,
                source: p,
                byteCount: (uint)eventsPathBytes.Length
            );
        }
        pEventPath[eventsPathBytes.Length] = 0;

        _eventPartition = TablePartition.Allocate(
            pathUtf8: pEventPath,
            pathLength: eventsPathBytes.Length,
            slabCapacityBytes: _options.SlabCapacityBytes
        );

        int configuredCount = 0;
        for (int i = 0; i < TableCapacity; i++)
        {
            if (_nativeState->MetricLut[i].IsConfigured != 0)
                configuredCount++;
        }

        _metricPartitionCount = configuredCount;
        _metricPartitions = (TablePartition**)
            NativeMemory.AlignedAlloc(
                byteCount: (nuint)(configuredCount * sizeof(TablePartition*)),
                alignment: 64
            );

        int partitionIdx = 0;
        for (int i = 0; i < TableCapacity; i++)
        {
            if (_nativeState->MetricLut[i].IsConfigured == 0)
                continue;

            var partition = TablePartition.Allocate(
                pathUtf8: _nativeState->MetricLut[i].HttpPathUtf8,
                pathLength: _nativeState->MetricLut[i].HttpPathLength,
                slabCapacityBytes: _options.SlabCapacityBytes
            );

            _metricPartitions[partitionIdx++] = partition;
            _nativeState->MetricLut[i].Partition = partition;
        }

        long now = Stopwatch.GetTimestamp();
        _nativeState->IsActive = 0;
        _nativeState->ForceFlush = 0;
        _nativeState->FlushGate = 0;
        _nativeState->LastNetworkError = 0;
        _nativeState->LastHttpStatus = 200;
        _nativeState->EventPartition = _eventPartition;
        _nativeState->MetricPartitions = _metricPartitions;
        _nativeState->MetricPartitionCount = configuredCount;
        _nativeState->OutboundRing = _outboundRing;
        _nativeState->FlushThresholdBytes = _options.FlushThresholdBytes;
        _nativeState->FlushTimeoutTicks = (Stopwatch.Frequency * _options.FlushTimeoutMs) / 1000;
        _nativeState->LastEventFlushTicks = now;

        if (configuredCount > 0)
        {
            _nativeState->MetricPartitionLastFlushTicks = (long*)
                NativeMemory.AlignedAlloc(
                    byteCount: (nuint)(configuredCount * sizeof(long)),
                    alignment: 64
                );
            for (int i = 0; i < configuredCount; i++)
            {
                _nativeState->MetricPartitionLastFlushTicks[i] = now;
            }
        }

        EnsureWorkerRunning();
    }

    private void EnsureWorkerRunning()
    {
        lock (_networkParker)
        {
            if (_networkThread == null || !_networkThread.IsAlive)
            {
                _cts = new CancellationTokenSource();
                _networkThread = new Thread(start: NetworkWorkerLoop)
                {
                    Name = $"ob-chd-n{_options.NodeId}",
                    IsBackground = true,
                    Priority = ThreadPriority.AboveNormal,
                };
                _networkThread.Start();
            }
        }
    }

    public int Start()
    {
        if (Volatile.Read(location: ref _isDisposed))
            return -1;

        if (Interlocked.CompareExchange(location1: ref _started, value: 1, comparand: 0) != 0)
            return EgressDriverVTable.Success;

        EnsureWorkerRunning();

        long now = Stopwatch.GetTimestamp();
        _nativeState->LastEventFlushTicks = now;
        for (int i = 0; i < _metricPartitionCount; i++)
        {
            _nativeState->MetricPartitionLastFlushTicks[i] = now;
        }

        Volatile.Write(location: ref _nativeState->IsActive, value: 1);
        _networkParker.Unpark();

        return EgressDriverVTable.Success;
    }

    public void Stop()
    {
        Interlocked.Exchange(location1: ref _started, value: 0);

        // 1. Force seal all active slabs so pending data enters the outbound ring and clear active flag
        if (_nativeState != null)
        {
            ForceSealAll(_nativeState);
            Volatile.Write(location: ref _nativeState->IsActive, value: 0);
        }

        // 2. Signal cancellation and unpark worker thread
        if (_cts != null)
        {
            try
            {
                _cts.Cancel();
            }
            catch (ObjectDisposedException) { }
        }

        _networkParker.Unpark();

        // 3. Wait for the socket worker to drain remaining tickets
        if (_networkThread is { IsAlive: true })
        {
            if (!_networkThread.Join(millisecondsTimeout: 5000))
            {
                NativeDiagnostics.FailFast(
                    "[ClickHouseStoreDriver] FATAL: Network worker thread failed to join within shutdown timeout.\n"u8
                );
            }
            _networkThread = null;
        }

        _cts?.Dispose();
        _cts = null;
    }

    public uint Register(EgressDriverRegistry registry)
    {
        ObjectDisposedException.ThrowIf(condition: _isDisposed, instance: this);

        var vTable = new EgressDriverVTable(
            pushEvents: &NativePushEvents,
            pushMetrics: &NativePushMetrics,
            flush: &NativeFlush,
            start: &NativeStart,
            stop: &NativeStop
        );

        uint slot = registry.RegisterDriver(
            context: _nativeState,
            vTable: in vTable,
            metrics: out EgressDriverMetrics* slotMetrics
        );
        _writer = new DriverMetricWriter(metrics: slotMetrics, driverTypeId: StaticDriverTypeId);
        _nativeState->DriverMetrics = slotMetrics;
        _registeredRegistry = registry;
        _registeredSlot = slot;
        return slot;
    }

    #region Pure Unmanaged Native Callbacks (Daemon Thread Confined)

    [MethodImpl(methodImplOptions: MethodImplOptions.AggressiveInlining)]
    private static int NativeStart(void* context)
    {
        var state = (ClickHouseDriverNativeState*)context;
        if (state == null)
            return ClickHouseDriverErrors.NullContext;

        Volatile.Write(location: ref state->IsActive, value: 1);
        state->NetworkWakeHandle.WakeIfSleeping();
        return EgressDriverVTable.Success;
    }

    [MethodImpl(methodImplOptions: MethodImplOptions.AggressiveInlining)]
    private static void NativeStop(void* context)
    {
        var state = (ClickHouseDriverNativeState*)context;
        if (state == null)
            return;

        // 1. Force seal all active slabs so pending data enters the outbound ring
        ForceSealAll(state);

        // 2. Mark inactive so hot path stops writing into partition slabs
        Volatile.Write(location: ref state->IsActive, value: 0);

        // 3. Wake unmanaged worker parker so it can drain remaining tickets
        state->NetworkWakeHandle.Unpark();
    }

    private static int NativePushEvents(
        void* context,
        ObservabilityBatchHeader* header,
        EventEnvelope* envelopes,
        int count
    )
    {
        var state = (ClickHouseDriverNativeState*)context;
        if (state == null)
            return ClickHouseDriverErrors.NullContext;

        if (Volatile.Read(location: ref state->IsActive) == 0 || count <= 0)
            return EgressDriverVTable.Success;

        if (envelopes == null)
            return ClickHouseDriverErrors.SlabCorrupt;

        // Sample asynchronous network / HTTP write rejection reported by socket worker
        int netErr = Volatile.Read(location: ref state->LastNetworkError);
        if (netErr != 0)
        {
            Interlocked.CompareExchange(
                location1: ref state->LastNetworkError,
                value: 0,
                comparand: netErr
            );
            return netErr;
        }

        TablePartition* partition = state->EventPartition;
        var ring = state->OutboundRing;
        if (partition == null || ring == null)
            return ClickHouseDriverErrors.SlabCorrupt;

        PartitionSlab* slab = partition->CurrentSlab;
        if (slab == null)
            return ClickHouseDriverErrors.SlabCorrupt;

        int bytesNeeded = count * sizeof(EventEnvelope);

        // Guard against single batch larger than slab capacity
        if (bytesNeeded > slab->CapacityBytes)
            return ClickHouseDriverErrors.SlabCorrupt;

        long start = Stopwatch.GetTimestamp();

        if (slab->BytesWritten + bytesNeeded > slab->CapacityBytes)
        {
            if (!partition->TrySealAndRotate(outboundRing: ring, now: start))
            {
                var errWriter = new DriverMetricWriter(
                    metrics: state->DriverMetrics,
                    driverTypeId: StaticDriverTypeId
                );
                errWriter.SeqlockIncrementSlot(slot: DriverCustomSlotIndex.Custom0, count: 1);
                return EgressDriverVTable.Success;
            }

            state->NetworkWakeHandle.WakeIfSleeping();
            state->LastEventFlushTicks = start;

            slab = partition->CurrentSlab;
            if (slab == null || (slab->BytesWritten + bytesNeeded > slab->CapacityBytes))
                return ClickHouseDriverErrors.SlabCorrupt;
        }

        Unsafe.CopyBlockUnaligned(
            destination: slab->WriteCursor,
            source: envelopes,
            byteCount: (uint)bytesNeeded
        );
        slab->WriteCursor += bytesNeeded;
        slab->BytesWritten += bytesNeeded;
        slab->RowCount += count;

        if (slab->BytesWritten >= state->FlushThresholdBytes)
        {
            if (partition->TrySealAndRotate(outboundRing: ring, now: start))
            {
                state->NetworkWakeHandle.WakeIfSleeping();
                state->LastEventFlushTicks = start;
            }
        }

        long elapsed = Stopwatch.GetTimestamp() - start;
        var writer = new DriverMetricWriter(
            metrics: state->DriverMetrics,
            driverTypeId: StaticDriverTypeId
        );
        writer.CommitBatch(itemCount: count, byteCount: bytesNeeded, elapsedTicks: elapsed);

        return EgressDriverVTable.Success;
    }

    private static int NativePushMetrics(
        void* context,
        ObservabilityBatchHeader* header,
        MetricSnapshotFrame* frames,
        int count
    )
    {
        var state = (ClickHouseDriverNativeState*)context;
        if (state == null)
            return ClickHouseDriverErrors.NullContext;

        if (Volatile.Read(location: ref state->IsActive) == 0 || count <= 0)
            return EgressDriverVTable.Success;

        if (frames == null)
            return ClickHouseDriverErrors.SlabCorrupt;

        int netErr = Volatile.Read(location: ref state->LastNetworkError);
        if (netErr != 0)
        {
            Interlocked.CompareExchange(
                location1: ref state->LastNetworkError,
                value: 0,
                comparand: netErr
            );
            return netErr;
        }

        ClickHouseMetricDescriptor* lut = state->MetricLut;
        var ring = state->OutboundRing;
        if (lut == null || ring == null)
            return ClickHouseDriverErrors.SlabCorrupt;

        long start = Stopwatch.GetTimestamp();
        int processed = 0;
        int bytesEgressed = 0;
        int droppedSlabs = 0;
        bool rotatedAny = false;

        for (int i = 0; i < count; i++)
        {
            ref readonly var frame = ref frames[i];

            if ((uint)frame.MetricTypeId >= (uint)TableCapacity)
                continue;

            ClickHouseMetricDescriptor* desc = &lut[frame.MetricTypeId];
            if (desc->IsConfigured == 0)
                continue;

            TablePartition* partition = desc->Partition;
            if (partition == null)
                continue;

            PartitionSlab* slab = partition->CurrentSlab;
            if (slab == null)
                continue;

            int rowSize = desc->RowSize;
            if (rowSize <= 0 || rowSize > slab->CapacityBytes)
                continue;

            if (slab->BytesWritten + rowSize > slab->CapacityBytes)
            {
                if (!partition->TrySealAndRotate(outboundRing: ring, now: start))
                {
                    droppedSlabs++;
                    continue;
                }

                rotatedAny = true;
                slab = partition->CurrentSlab;
                if (slab == null || (slab->BytesWritten + rowSize > slab->CapacityBytes))
                    continue;
            }

            int written = desc->Encoder(
                in frame,
                unchecked(++state->MetricSequenceCounter),
                slab->WriteCursor,
                rowSize
            );

            if (written > 0)
            {
                slab->WriteCursor += written;
                slab->BytesWritten += written;
                slab->RowCount++;

                processed++;
                bytesEgressed += written;
            }

            if (slab->BytesWritten >= state->FlushThresholdBytes)
            {
                if (partition->TrySealAndRotate(outboundRing: ring, now: start))
                {
                    rotatedAny = true;
                }
            }
        }

        if (rotatedAny)
        {
            state->NetworkWakeHandle.WakeIfSleeping();
        }

        long elapsed = Stopwatch.GetTimestamp() - start;
        var writer = new DriverMetricWriter(
            metrics: state->DriverMetrics,
            driverTypeId: StaticDriverTypeId
        );
        writer.CommitBatch(itemCount: processed, byteCount: bytesEgressed, elapsedTicks: elapsed);

        if (droppedSlabs > 0)
        {
            writer.SeqlockIncrementSlot(
                slot: DriverCustomSlotIndex.Custom0,
                count: (ulong)droppedSlabs
            );
        }

        return EgressDriverVTable.Success;
    }

    private static int NativeFlush(void* context)
    {
        var state = (ClickHouseDriverNativeState*)context;
        if (state == null || Volatile.Read(location: ref state->IsActive) == 0)
            return EgressDriverVTable.Success;

        var ring = state->OutboundRing;
        if (ring == null)
            return EgressDriverVTable.Success;

        if (
            Interlocked.CompareExchange(location1: ref state->FlushGate, value: 1, comparand: 0)
            != 0
        )
            return EgressDriverVTable.Success;

        try
        {
            long now = Stopwatch.GetTimestamp();
            bool force = Volatile.Read(location: ref state->ForceFlush) != 0;
            bool rotatedAny = false;

            // 1. Event Partition
            TablePartition* evPartition = state->EventPartition;
            if (
                evPartition != null
                && evPartition->CurrentSlab != null
                && evPartition->CurrentSlab->HasData
            )
            {
                if (force || (now - state->LastEventFlushTicks) >= state->FlushTimeoutTicks)
                {
                    if (evPartition->TrySealAndRotate(outboundRing: ring, now: now))
                    {
                        rotatedAny = true;
                        state->LastEventFlushTicks = now;
                    }
                }
            }

            // 2. Metric Partitions
            TablePartition** metricPartitions = state->MetricPartitions;
            if (metricPartitions != null && state->MetricPartitionLastFlushTicks != null)
            {
                int count = state->MetricPartitionCount;
                for (int i = 0; i < count; i++)
                {
                    TablePartition* partition = metricPartitions[i];
                    if (
                        partition != null
                        && partition->CurrentSlab != null
                        && partition->CurrentSlab->HasData
                    )
                    {
                        if (
                            force
                            || (now - state->MetricPartitionLastFlushTicks[i])
                                >= state->FlushTimeoutTicks
                        )
                        {
                            if (partition->TrySealAndRotate(outboundRing: ring, now: now))
                            {
                                rotatedAny = true;
                                state->MetricPartitionLastFlushTicks[i] = now;
                            }
                        }
                    }
                }
            }

            if (rotatedAny)
            {
                state->NetworkWakeHandle.WakeIfSleeping();
            }

            return EgressDriverVTable.Success;
        }
        finally
        {
            Volatile.Write(location: ref state->FlushGate, value: 0);
        }
    }

    #endregion

    #region Dedicated Socket Network Worker (Pure Consumer)

    private void NetworkWorkerLoop()
    {
        var token = _cts?.Token ?? CancellationToken.None;
        var ring = _outboundRing;
        var socket = _socket;

        const int WarmSpinIterations = 32;
        int idleCycles = 0;

        while (!token.IsCancellationRequested && !Volatile.Read(location: ref _isDisposed))
        {
            try
            {
                // 1. Drain all available outbound tickets in batch
                bool drainedAny = false;
                while (ring != null && ring->TryGetReadPointer(item: out BatchTicket* ticket))
                {
                    DrainBatchTicket(ticket: ticket, ring: ring, socket: socket);
                    drainedAny = true;

                    if (token.IsCancellationRequested)
                        break;
                }

                if (drainedAny)
                {
                    idleCycles = 0;
                    continue;
                }

                if (token.IsCancellationRequested || Volatile.Read(location: ref _isDisposed))
                    break;

                // 2. Warm spin backoff
                if (idleCycles < WarmSpinIterations)
                {
                    idleCycles++;
                    Thread.SpinWait(8);
                    continue;
                }

                // 3. Atomic Two-Phase Handshake: Pre-arm before checking ring
                if (!_networkParker.TryArm())
                {
                    idleCycles = 0;
                    continue;
                }

                // 4. Safety check while armed: verify ring didn't receive a ticket during arming
                if (ring != null && !ring->IsEmpty)
                {
                    _networkParker.Disarm();
                    idleCycles = 0;
                    continue;
                }

                // 5. Park in kernel wait. Latch idleCycles so subsequent empty loops do not re-spin
                _networkParker.Park(timeoutMs: 50);
                idleCycles = WarmSpinIterations;
            }
            catch (Exception)
            {
                EgressDriverMetrics* m = _nativeState != null ? _nativeState->DriverMetrics : null;
                var workerWriter = new DriverMetricWriter(
                    metrics: m,
                    driverTypeId: StaticDriverTypeId
                );
                workerWriter.AtomicIncrementSlot(slot: DriverCustomSlotIndex.Custom1, count: 1);

                if (_nativeState != null)
                {
                    Volatile.Write(
                        location: ref _nativeState->LastNetworkError,
                        value: ClickHouseDriverErrors.SocketConnectFailed
                    );
                }

                if (token.IsCancellationRequested || Volatile.Read(location: ref _isDisposed))
                    break;

                _networkParker.Park(timeoutMs: 50);
                idleCycles = WarmSpinIterations;
            }
        }

        // Final drain on shutdown: flush remaining tickets in the outbound ring
        if (ring != null)
        {
            try
            {
                while (ring->TryGetReadPointer(item: out BatchTicket* ticket))
                {
                    DrainBatchTicket(ticket: ticket, ring: ring, socket: socket);
                }
            }
            catch { }
        }
    }

    private void DrainBatchTicket(
        BatchTicket* ticket,
        NativeSpscRing<BatchTicket>* ring,
        ZeroAllocClickHouseSocket socket
    )
    {
        bool sent;
        try
        {
            sent = socket.SendBatch(
                headroomStart: ticket->Slab->BasePointer,
                payloadOffset: PartitionSlab.HeadroomBytes,
                pathUtf8: ticket->PathUtf8,
                pathLength: ticket->PathLength,
                payloadBytes: ticket->PayloadBytes
            );
        }
        catch (Exception)
        {
            sent = false;
        }
        finally
        {
            // Mandatory reclamation prevents ring buffer deadlocks
            ticket->Slab->Reset(now: Stopwatch.GetTimestamp());
            ring->CommitRead();
        }

        EgressDriverMetrics* m = _nativeState != null ? _nativeState->DriverMetrics : null;
        var workerWriter = new DriverMetricWriter(metrics: m, driverTypeId: StaticDriverTypeId);

        if (sent)
        {
            workerWriter.AtomicIncrementSlot(slot: DriverCustomSlotIndex.Custom2, count: 1);
            if (_nativeState != null)
            {
                Volatile.Write(location: ref _nativeState->LastNetworkError, value: 0);
                Volatile.Write(location: ref _nativeState->LastHttpStatus, value: 200);
            }
        }
        else
        {
            workerWriter.AtomicIncrementSlot(slot: DriverCustomSlotIndex.Custom1, count: 1);

            int httpStatus = socket.LastStatusCode;
            int errCode =
                (httpStatus > 0 && httpStatus != 200)
                    ? ClickHouseDriverErrors.NonSuccessStatusCode
                    : ClickHouseDriverErrors.SocketConnectFailed;

            if (_nativeState != null)
            {
                Volatile.Write(location: ref _nativeState->LastNetworkError, value: errCode);
                Volatile.Write(location: ref _nativeState->LastHttpStatus, value: httpStatus);
            }
        }
    }

    #endregion

    public void ForceSealAll() => ForceSealAll(_nativeState);

    public static void ForceSealAll(ClickHouseDriverNativeState* state)
    {
        if (state == null)
            return;

        Volatile.Write(location: ref state->ForceFlush, value: 1);
        try
        {
            var spinner = new SpinWait();
            while (
                Interlocked.CompareExchange(location1: ref state->FlushGate, value: 1, comparand: 0)
                != 0
            )
            {
                spinner.SpinOnce();
            }

            try
            {
                long now = Stopwatch.GetTimestamp();
                var ring = state->OutboundRing;
                if (ring == null)
                    return;

                bool rotatedAny = false;

                TablePartition* ev = state->EventPartition;
                if (ev != null && ev->CurrentSlab != null && ev->CurrentSlab->HasData)
                {
                    if (ev->TrySealAndRotate(outboundRing: ring, now: now))
                        rotatedAny = true;
                }

                TablePartition** metrics = state->MetricPartitions;
                if (metrics != null)
                {
                    int count = state->MetricPartitionCount;
                    for (int i = 0; i < count; i++)
                    {
                        TablePartition* p = metrics[i];
                        if (p != null && p->CurrentSlab != null && p->CurrentSlab->HasData)
                        {
                            if (p->TrySealAndRotate(outboundRing: ring, now: now))
                                rotatedAny = true;
                        }
                    }
                }

                if (rotatedAny)
                {
                    state->NetworkWakeHandle.WakeIfSleeping();
                }
            }
            finally
            {
                Volatile.Write(location: ref state->FlushGate, value: 0);
            }
        }
        finally
        {
            Volatile.Write(location: ref state->ForceFlush, value: 0);
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
            return;
        _isDisposed = true;

        if (_registeredRegistry != null && _registeredSlot.HasValue)
        {
            try
            {
                _registeredRegistry.UnregisterDriver(_registeredSlot.Value);
            }
            catch { }
            _registeredRegistry = null;
            _registeredSlot = null;
        }

        // Ensure the worker thread is stopped and the outbound ring is drained
        Stop();

        // Disconnect native references
        if (_nativeState != null)
        {
            _nativeState->EventPartition = null;
            _nativeState->MetricPartitions = null;
            _nativeState->OutboundRing = null;
        }

        // Free managed and native network resources
        _socket.Dispose();
        _networkParker.Dispose();

        if (_eventPartition != null)
        {
            if (_eventPartition->PathUtf8 != null)
            {
                NativeMemory.Free(ptr: _eventPartition->PathUtf8);
            }
            TablePartition.Free(partition: _eventPartition);
        }

        if (_metricPartitions != null)
        {
            for (int i = 0; i < _metricPartitionCount; i++)
            {
                if (_metricPartitions[i] != null)
                {
                    TablePartition.Free(partition: _metricPartitions[i]);
                }
            }
            NativeMemory.AlignedFree(ptr: _metricPartitions);
        }

        // Free LUT and native state memory
        if (_nativeState != null)
        {
            if (_nativeState->MetricPartitionLastFlushTicks != null)
            {
                NativeMemory.AlignedFree(ptr: _nativeState->MetricPartitionLastFlushTicks);
            }

            if (_nativeState->MetricLut != null)
            {
                for (int i = 0; i < TableCapacity; i++)
                {
                    if (_nativeState->MetricLut[i].IsConfigured != 0)
                    {
                        _nativeState->MetricLut[i].Dispose();
                    }
                }
                NativeMemory.AlignedFree(ptr: _nativeState->MetricLut);
            }

            NativeMemory.AlignedFree(ptr: _nativeState);
        }

        if (_outboundRing != null)
        {
            NativeSpscRing<BatchTicket>.Free(ring: _outboundRing);
        }
    }

    [StructLayout(layoutKind: LayoutKind.Sequential, Pack = 8)]
    public struct ClickHouseDriverNativeState
    {
        public NativeThreadParkerHandle NetworkWakeHandle;
        public int IsActive;
        public int ForceFlush;
        public int FlushGate;
        public int LastNetworkError;
        public int LastHttpStatus;
        public int Padding;
        public EgressDriverMetrics* DriverMetrics;
        public ClickHouseMetricDescriptor* MetricLut;
        public NativeSpscRing<BatchTicket>* OutboundRing;

        public TablePartition* EventPartition;
        public TablePartition** MetricPartitions;
        public int MetricPartitionCount;

        public int FlushThresholdBytes;
        public long FlushTimeoutTicks;
        public long LastEventFlushTicks;
        public long* MetricPartitionLastFlushTicks;
        public uint MetricSequenceCounter;
    }
}
