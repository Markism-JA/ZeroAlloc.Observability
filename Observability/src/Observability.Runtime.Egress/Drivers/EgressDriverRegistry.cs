using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core.Egress;
using Observability.Core.Events;
using Observability.Core.Metrics;
using Observability.Core.Protocol;
using Observability.Runtime.Egress.Engine;

namespace Observability.Runtime.Egress.Drivers;

public sealed unsafe class EgressDriverRegistry : IDisposable
{
    public const int MaxDriverCeiling = 64;
    public const uint MaxConsecutiveFailuresBeforeEviction = 5;
    private const nuint _slabAlignment = 64;

    private readonly int _capacity;
    private readonly bool _ownsMetricsSlab;
    private readonly EgressDriverSlot* _slots;
    private readonly EgressDriverMetrics* _metricsSlab;
    private readonly Lock _lifecycleLock = new();

    private ulong _activeMask;
    private long _egressEpoch;
    private int _activeSweepers;
    private bool _isRunning;
    private bool _isDisposed;

    // Attached telemetry contexts
    private EgressDaemonMetrics* _metricsSlot;
    private DaemonDiagnosticLog _diagnosticLog;

    /// <summary>
    /// Current bitmask of all actively registered drivers.
    /// </summary>
    public ulong ActiveMask => Volatile.Read(ref _activeMask);

    public bool HasActiveSweepers => Volatile.Read(ref _activeSweepers) > 0;

    public bool IsRunning => Volatile.Read(ref _isRunning);

    /// <summary>
    /// Current epoch counter driven by active egress sweeper sweeps.
    /// Monotonically incremented to ensure safe, lock-free driver unregistration.
    /// </summary>
    public ulong CurrentEpoch => (ulong)Volatile.Read(ref _egressEpoch);

    public EgressDriverRegistry(
        EgressDriverMetrics* sharedMetricsSlab = null,
        int maxDrivers = MaxDriverCeiling
    )
    {
        if (maxDrivers is <= 0 or > MaxDriverCeiling)
            throw new ArgumentOutOfRangeException(
                nameof(maxDrivers),
                maxDrivers,
                $"Capacity must be 1..{MaxDriverCeiling}."
            );

        _capacity = maxDrivers;

        // Allocate 64-byte cache-aligned slot descriptors on the private heap
        nuint slotBytes = (nuint)(MaxDriverCeiling * sizeof(EgressDriverSlot));
        _slots = (EgressDriverSlot*)NativeMemory.AlignedAlloc(slotBytes, _slabAlignment);
        NativeMemory.Clear(_slots, slotBytes);

        // Bind metrics slab to shared memory (DRVM) if provided, or allocate fallback heap slab
        nuint metricBytes = (nuint)(MaxDriverCeiling * sizeof(EgressDriverMetrics));
        if (sharedMetricsSlab != null)
        {
            _metricsSlab = sharedMetricsSlab;
            _ownsMetricsSlab = false;
        }
        else
        {
            _metricsSlab = (EgressDriverMetrics*)
                NativeMemory.AlignedAlloc(metricBytes, _slabAlignment);
            _ownsMetricsSlab = true;
        }

        NativeMemory.Clear(_metricsSlab, metricBytes);

        _activeMask = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void BindTelemetry(EgressDaemonMetrics* metricsSlot, DaemonDiagnosticLog diagnosticLog)
    {
        _metricsSlot = metricsSlot;
        _diagnosticLog = diagnosticLog;
    }

    /// <summary>
    /// Registers a dynamic driver and yields its dedicated cache-aligned metrics slot pointer.
    /// If the registry is already started, the driver's Start callback is invoked automatically.
    /// </summary>
    public uint RegisterDriver(
        void* context,
        in EgressDriverVTable vTable,
        out EgressDriverMetrics* metrics
    )
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);

        lock (_lifecycleLock)
        {
            ulong current = Volatile.Read(ref _activeMask);
            ulong available = ~current;

            int driverId = BitOperations.TrailingZeroCount(available);
            if (driverId >= _capacity)
            {
                throw new InvalidOperationException(
                    $"Registry reached capacity of {_capacity} slots."
                );
            }

            EgressDriverSlot* slot = _slots + driverId;
            slot->DriverId = (uint)driverId;
            slot->TargetMask = 1UL << driverId;
            slot->Context = context;
            slot->VTable = vTable;
            slot->ConsecutiveFailures = 0;
            slot->TotalFailures = 0;

            // Initialize isolated 64-byte metric slot in DRVM
            EgressDriverMetrics* driverMetric = _metricsSlab + driverId;
            NativeMemory.Clear(driverMetric, (nuint)sizeof(EgressDriverMetrics));
            driverMetric->DriverId = (ushort)driverId;
            metrics = driverMetric;

            // Late-registration auto-start: spin up worker if registry is already active
            if (_isRunning && slot->VTable.Start != null)
            {
                int status = slot->VTable.Start(slot->Context);
                if (status != EgressDriverVTable.Success)
                {
                    HandleDriverFault(slot, (ushort)driverId, status);
                }
            }

            Thread.MemoryBarrier();

            // Publish active bit with release semantics
            Volatile.Write(ref _activeMask, current | (1UL << driverId));

            return (uint)driverId;
        }
    }

    /// <summary>
    /// Binds a well-known reserved driver slot (e.g. system drivers like SharedMemoryStoreDriver).
    /// </summary>
    internal void RegisterReservedDriver(
        uint reservedId,
        void* context,
        in EgressDriverVTable vTable,
        out EgressDriverMetrics* metrics
    )
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);

        if (reservedId >= (uint)_capacity)
            ThrowDriverOutOfRange(reservedId);

        lock (_lifecycleLock)
        {
            ulong mask = 1UL << (int)reservedId;
            if ((Volatile.Read(ref _activeMask) & mask) != 0)
                throw new InvalidOperationException($"Slot {reservedId} is already occupied.");

            EgressDriverSlot* slot = _slots + reservedId;
            slot->DriverId = reservedId;
            slot->TargetMask = mask;
            slot->Context = context;
            slot->VTable = vTable;
            slot->ConsecutiveFailures = 0;
            slot->TotalFailures = 0;

            EgressDriverMetrics* driverMetric = _metricsSlab + reservedId;
            NativeMemory.Clear(driverMetric, (nuint)sizeof(EgressDriverMetrics));
            driverMetric->DriverId = (ushort)reservedId;
            metrics = driverMetric;

            // Late-registration auto-start
            if (_isRunning && slot->VTable.Start != null)
            {
                int status = slot->VTable.Start(slot->Context);
                if (status != EgressDriverVTable.Success)
                {
                    HandleDriverFault(slot, (ushort)reservedId, status);
                }
            }

            Thread.MemoryBarrier();
            Volatile.Write(ref _activeMask, Volatile.Read(ref _activeMask) | mask);
        }
    }

    internal void RegisterReservedDriver(
        uint reservedId,
        void* context,
        in EgressDriverVTable vTable
    ) => RegisterReservedDriver(reservedId, context, in vTable, out _);

    /// <summary>
    /// Control-plane unregistration: revokes visibility, drains sweeps, stops the worker, and clears the slot.
    /// </summary>
    public void UnregisterDriver(uint driverId)
    {
        if (driverId >= (uint)_capacity)
            return;

        lock (_lifecycleLock)
        {
            ulong mask = 1UL << (int)driverId;
            ulong current = Volatile.Read(ref _activeMask);
            if ((current & mask) == 0)
                return;

            // 1. Instantly revoke visibility from the hot dispatch path
            Volatile.Write(ref _activeMask, current & ~mask);

            // 2. Wait 2 epoch cycles for active sweeper passes to drain
            DrainSweepers();

            EgressDriverSlot* slot = _slots + driverId;

            // 3. Stop driver worker thread if running
            if (_isRunning && slot->VTable.Stop != null)
            {
                slot->VTable.Stop(slot->Context);
            }

            // 4. Wipe slot descriptor and reset metrics
            slot->Context = null;
            slot->VTable = default;
            slot->ConsecutiveFailures = 0;

            NativeMemory.Clear(_metricsSlab + driverId, (nuint)sizeof(EgressDriverMetrics));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public EgressDriverMetrics* GetDriverMetrics(uint driverId)
    {
        if (driverId >= (uint)_capacity)
            ThrowDriverOutOfRange(driverId);

        return _metricsSlab + driverId;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AdvanceEpoch() => Interlocked.Increment(ref _egressEpoch);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void EnterSweeper() => Interlocked.Increment(ref _activeSweepers);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ExitSweeper() => Interlocked.Decrement(ref _activeSweepers);

    /// <summary>
    /// Dispatches an event batch using direct status checking with zero managed try/catch overhead.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void DispatchEvents(
        ObservabilityBatchHeader* header,
        EventEnvelope* envelopes,
        int count
    )
    {
        ulong targets = Volatile.Read(ref _activeMask);
        while (targets != 0)
        {
            int index = BitOperations.TrailingZeroCount(targets);
            EgressDriverSlot* slot = _slots + index;

            if (slot->VTable.PushEvents != null)
            {
                int status = slot->VTable.PushEvents(slot->Context, header, envelopes, count);
                if (status != EgressDriverVTable.Success)
                {
                    HandleDriverFault(slot, (ushort)index, status);
                }
                else
                {
                    slot->ConsecutiveFailures = 0;
                }
            }

            targets &= targets - 1;
        }
    }

    /// <summary>
    /// Dispatches a metric snapshot frame batch using direct status checking.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void DispatchMetrics(
        ObservabilityBatchHeader* header,
        MetricSnapshotFrame* frames,
        int count
    )
    {
        ulong targets = Volatile.Read(ref _activeMask);
        while (targets != 0)
        {
            int index = BitOperations.TrailingZeroCount(targets);
            EgressDriverSlot* slot = _slots + index;

            if (slot->VTable.PushMetrics != null)
            {
                int status = slot->VTable.PushMetrics(slot->Context, header, frames, count);
                if (status != EgressDriverVTable.Success)
                {
                    HandleDriverFault(slot, (ushort)index, status);
                }
                else
                {
                    slot->ConsecutiveFailures = 0;
                }
            }

            targets &= targets - 1;
        }
    }

    /// <summary>
    /// Triggers synchronous staging buffer flushes across all active drivers.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void FlushAll()
    {
        ulong targets = Volatile.Read(ref _activeMask);
        while (targets != 0)
        {
            int index = BitOperations.TrailingZeroCount(targets);
            EgressDriverSlot* slot = _slots + index;

            if (slot->VTable.Flush != null)
            {
                int status = slot->VTable.Flush(slot->Context);
                if (status != EgressDriverVTable.Success)
                {
                    HandleDriverFault(slot, (ushort)index, status);
                }
                else
                {
                    slot->ConsecutiveFailures = 0;
                }
            }

            targets &= targets - 1;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void HandleDriverFault(EgressDriverSlot* slot, ushort driverId, int errorCode)
    {
        slot->ConsecutiveFailures++;
        slot->TotalFailures++;

        if (_metricsSlot != null)
        {
            Interlocked.Increment(ref _metricsSlot->DriverErrorsTotal);
        }

        ulong epoch = CurrentEpoch;
        _diagnosticLog?.Append(
            DaemonEventKind.DriverFaulted,
            tagUtf8: "VTABLE_FAULT"u8,
            driverId: driverId,
            failures: slot->ConsecutiveFailures,
            errorCode: errorCode,
            epoch: epoch
        );

        // Trip the circuit breaker if fault threshold is exceeded
        if (slot->ConsecutiveFailures >= MaxConsecutiveFailuresBeforeEviction)
        {
            ulong mask = 1UL << driverId;
            ulong current;
            ulong next;
            do
            {
                current = Volatile.Read(ref _activeMask);
                next = current & ~mask;
            } while (Interlocked.CompareExchange(ref _activeMask, next, current) != current);

            _diagnosticLog?.Append(
                DaemonEventKind.DriverAutoDisabled,
                tagUtf8: "CIRCUIT_BREAKER_TRIPPED"u8,
                driverId: driverId,
                failures: slot->ConsecutiveFailures,
                errorCode: errorCode,
                epoch: epoch
            );
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public EgressDriverSlot* GetSlot(uint driverId)
    {
        if (driverId >= (uint)_capacity)
            ThrowDriverOutOfRange(driverId);

        return _slots + driverId;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowDriverOutOfRange(uint driverId) =>
        throw new ArgumentOutOfRangeException(
            nameof(driverId),
            driverId,
            $"Driver index out of range [0..{MaxDriverCeiling - 1}]."
        );

    public void StartAll()
    {
        lock (_lifecycleLock)
        {
            Volatile.Write(ref _isRunning, true);

            ulong targets = Volatile.Read(ref _activeMask);
            while (targets != 0)
            {
                int index = BitOperations.TrailingZeroCount(targets);
                EgressDriverSlot* slot = _slots + index;

                if (slot->VTable.Start != null)
                {
                    int status = slot->VTable.Start(slot->Context);
                    if (status != EgressDriverVTable.Success)
                    {
                        HandleDriverFault(slot, (ushort)index, status);
                    }
                }

                targets &= targets - 1;
            }
        }
    }

    public void StopAll()
    {
        lock (_lifecycleLock)
        {
            Volatile.Write(ref _isRunning, false);

            ulong targets = Volatile.Read(ref _activeMask);
            while (targets != 0)
            {
                int index = BitOperations.TrailingZeroCount(targets);
                EgressDriverSlot* slot = _slots + index;

                if (slot->VTable.Stop != null)
                {
                    slot->VTable.Stop(slot->Context);
                }

                targets &= targets - 1;
            }
        }
    }

    private void DrainSweepers()
    {
        if (Volatile.Read(ref _activeSweepers) > 0)
        {
            long waitEpoch = Volatile.Read(ref _egressEpoch) + 2;
            SpinWait spinner = default;
            while (
                Volatile.Read(ref _activeSweepers) > 0
                && Volatile.Read(ref _egressEpoch) < waitEpoch
            )
            {
                spinner.SpinOnce();
            }
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
            return;

        _isDisposed = true;

        // 1. Stop all registered driver worker threads first
        StopAll();

        // 2. Revoke active mask
        Volatile.Write(ref _activeMask, 0);

        // 3. Drain and deallocate
        DrainSweepers();

        // 4. Free slot descriptors on host heap
        if (_slots != null)
        {
            NativeMemory.AlignedFree(_slots);
        }

        // 5. Only free metrics slab if registry allocated it privately on heap
        if (_ownsMetricsSlab && _metricsSlab != null)
        {
            NativeMemory.AlignedFree(_metricsSlab);
        }
    }
}
