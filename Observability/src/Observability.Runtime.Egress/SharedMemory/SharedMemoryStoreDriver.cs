using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Memory.Collections.CircularWindow;
using Observability.Core.Egress;
using Observability.Core.Egress.Attributes;
using Observability.Core.Events;
using Observability.Core.Metrics;
using Observability.Core.Protocol;
using Observability.Runtime.Egress.Drivers;
using Observability.Runtime.Egress.Engine;
using Observability.Runtime.Egress.Hosting;
using Platform.Memory.Shared;
using Platform.Time;

namespace Observability.Runtime.Egress.SharedMemory;

[EgressDriver(
    driverTypeId: StaticDriverTypeId,
    name: "SharedMemory",
    description: "In-memory circular event window and double-buffered latest metric slab"
)]
[DriverCustomSlot(
    DriverCustomSlotIndex.Custom0,
    name: "ValidationFailures",
    unit: "batches",
    description: "Batches rejected due to null context, corrupted cursor, or invalid payload pointers"
)]
[DriverError(
    SharedMemoryDriverErrors.NullContext,
    nameof(SharedMemoryDriverErrors.NullContext),
    "Context pointer passed to VTable callback was null"
)]
[DriverError(
    SharedMemoryDriverErrors.NullBatchData,
    nameof(SharedMemoryDriverErrors.NullBatchData),
    "Batch envelope or frame pointer was null while count > 0"
)]
[DriverError(
    SharedMemoryDriverErrors.CursorCorrupted,
    nameof(SharedMemoryDriverErrors.CursorCorrupted),
    "Ring buffer cursor, memory slot pointer, or registry table is null or out of bounds"
)]
public sealed unsafe class SharedMemoryStoreDriver : IDisposable
{
    public const ushort StaticDriverTypeId = 0x0001;
    private const uint _sharedMemoryDriverId = EgressRouteMask.SharedMemoryDriverSlot;
    private const int _defaultEventCapacity = EgressHostOptions.DefaultTelemetryEventCapacity;
    private const int _defaultDaemonEventCapacity = EgressHostOptions.DefaultDaemonEventCapacity;

    private readonly SharedMemorySession _session;
    private readonly DaemonDiagnosticLog _daemonLog;
    private readonly SharedStoreState* _nativeState;
    private readonly MetricRegistry* _registry;
    private EgressDriverMetrics* _driverMetrics;
    private bool _isDisposed;

    public DaemonDiagnosticLog DaemonLog => _daemonLog;
    public EgressDaemonMetrics* DaemonMetrics => _nativeState->DaemonMetrics;
    public EgressDriverMetrics* Metrics => _driverMetrics;
    public MetricRegistry* Registry => _registry;

    public SharedMemoryStoreDriver(
        SharedMemorySession session,
        int eventCapacity = _defaultEventCapacity,
        int daemonEventCapacity = _defaultDaemonEventCapacity,
        PlatformClockBlock* clock = null
    )
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));

        // Resolve raw partitions from the active shared memory session
        SharedMemoryRegion daemRegion = session.GetRegion(SharedMemSegments.DaemonMetrics);
        SharedMemoryRegion devtRegion = session.GetRegion(SharedMemSegments.DaemonEvents);
        SharedMemoryRegion metrRegion = session.GetRegion(SharedMemSegments.MetricSlab);
        SharedMemoryRegion evntRegion = session.GetRegion(SharedMemSegments.EventWindow);

        // Allocate 64-byte aligned state descriptor slot
        _nativeState = (SharedStoreState*)
            NativeMemory.AlignedAlloc((nuint)sizeof(SharedStoreState), 64);
        NativeMemory.Clear(_nativeState, (nuint)sizeof(SharedStoreState));

        // Bind and format the unmanaged MetricRegistry directly at offset 0 of the METR partition
        _registry = MetricRegistry.Format(metrRegion.Pointer);

        // Direct layout bindings
        _nativeState->DaemonMetrics = (EgressDaemonMetrics*)daemRegion.Pointer;
        _nativeState->MetricRegistry = _registry;
        // MetricSlots strictly follow the 64-KiB registry region
        _nativeState->MetricSlots = (DoubleBufferedSlot*)(
            metrRegion.Pointer + MetricSlabLayout.RegistryBytes
        );
        _nativeState->MaxMetricTypes = MetricSlabLayout.MaxMetricTypes;

        // Initialize DoubleBufferedSlots to empty state (-1)
        for (int i = 0; i < MetricSlabLayout.MaxMetricTypes; i++)
        {
            _nativeState->MetricSlots[i].ActiveIndex = -1;
            _nativeState->MetricSlots[i].Sequence = 0;
        }

        // Circular window layout: 8-byte cursor at offset 0, slots at offset 64
        _nativeState->EventWriteCursorPtr = (long*)evntRegion.Pointer;
        _nativeState->EventSlots = (CircularWindowSlot<EventEnvelope>*)(evntRegion.Pointer + 64);
        _nativeState->EventCapacity = eventCapacity;
        _nativeState->EventMask = eventCapacity - 1;

        // Initialize dedicated daemon event log with deterministic clock support
        _daemonLog = new DaemonDiagnosticLog(devtRegion.Pointer, daemonEventCapacity, clock);
    }

    /// <summary>
    /// Registers this driver into reserved Slot 0 of the <see cref="EgressDriverRegistry"/>
    /// and marks its static DriverTypeId in shared memory.
    /// </summary>
    public void Register(EgressDriverRegistry registry)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);

        var vTable = new EgressDriverVTable(
            pushEvents: &NativePushEvents,
            pushMetrics: &NativePushMetrics,
            flush: &NativeFlush,
            start: null,
            stop: null
        );

        registry.RegisterReservedDriver(
            _sharedMemoryDriverId,
            _nativeState,
            in vTable,
            out _driverMetrics
        );

        if (_driverMetrics != null)
        {
            _driverMetrics->DriverTypeId = StaticDriverTypeId;
        }

        _nativeState->DriverMetrics = _driverMetrics;
    }

    #region Pure Unmanaged Native Callbacks

    private static int NativePushEvents(
        void* context,
        ObservabilityBatchHeader* header,
        EventEnvelope* envelopes,
        int count
    )
    {
        var state = (SharedStoreState*)context;
        if (state == null)
            return SharedMemoryDriverErrors.NullContext;

        if (envelopes == null && count > 0)
        {
            RecordValidationFailure(state->DriverMetrics);
            return SharedMemoryDriverErrors.NullBatchData;
        }

        if (state->EventWriteCursorPtr == null || state->EventSlots == null)
        {
            RecordValidationFailure(state->DriverMetrics);
            return SharedMemoryDriverErrors.CursorCorrupted;
        }

        if (count == 0)
            return EgressDriverVTable.Success;

        long start = Stopwatch.GetTimestamp();

        NativeCircularWindow<EventEnvelope>.AppendRaw(
            state->EventSlots,
            state->EventWriteCursorPtr,
            state->EventMask,
            envelopes,
            count
        );

        long elapsed = Stopwatch.GetTimestamp() - start;

        CommitTransitMetrics(
            state->DriverMetrics,
            itemCount: count,
            byteCount: count * sizeof(EventEnvelope),
            elapsedTicks: elapsed
        );

        return EgressDriverVTable.Success;
    }

    private static int NativePushMetrics(
        void* context,
        ObservabilityBatchHeader* header,
        MetricSnapshotFrame* frames,
        int count
    )
    {
        var state = (SharedStoreState*)context;
        if (state == null)
            return SharedMemoryDriverErrors.NullContext;

        if (frames == null && count > 0)
        {
            RecordValidationFailure(state->DriverMetrics);
            return SharedMemoryDriverErrors.NullBatchData;
        }

        // Validate double-buffered storage slab and unmanaged registry table pointers
        if (
            state->MetricSlots == null
            || state->MetricRegistry == null
            || state->MaxMetricTypes <= 0
        )
        {
            RecordValidationFailure(state->DriverMetrics);
            return SharedMemoryDriverErrors.CursorCorrupted;
        }

        if (count == 0)
            return EgressDriverVTable.Success;

        long start = Stopwatch.GetTimestamp();

        LatestMetricStore.UpdateBatchRaw(
            state->MetricSlots,
            state->MetricRegistry,
            state->MaxMetricTypes,
            frames,
            count
        );

        long elapsed = Stopwatch.GetTimestamp() - start;

        CommitTransitMetrics(
            state->DriverMetrics,
            itemCount: count,
            byteCount: count * sizeof(MetricSnapshotFrame),
            elapsedTicks: elapsed
        );

        return EgressDriverVTable.Success;
    }

    private static int NativeFlush(void* context) => EgressDriverVTable.Success;

    #endregion

    #region Hot-Path Metrics Helpers

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CommitTransitMetrics(
        EgressDriverMetrics* m,
        int itemCount,
        int byteCount,
        long elapsedTicks
    )
    {
        if (m == null)
            return;

        Volatile.Write(ref m->Version, m->Version + 1);
        m->BatchesProcessed++;
        m->ItemsProcessed += (ulong)itemCount;
        m->BytesEgressed += (ulong)byteCount;
        m->LastTransitDurationTicks = elapsedTicks;
        Volatile.Write(ref m->Version, m->Version + 1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void RecordValidationFailure(EgressDriverMetrics* m)
    {
        if (m == null)
            return;

        Volatile.Write(ref m->Version, m->Version + 1);
        m->Custom0++;
        Volatile.Write(ref m->Version, m->Version + 1);
    }

    #endregion

    public void Dispose()
    {
        if (_isDisposed)
            return;

        _isDisposed = true;

        if (_nativeState != null)
        {
            NativeMemory.AlignedFree(_nativeState);
        }
    }
}
