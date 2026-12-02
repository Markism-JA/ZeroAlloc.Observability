using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core.Egress;
using Observability.Core.Metrics;

namespace Observability.Runtime.Egress.SharedMemory;

/// <summary>
/// Cache-line aligned storage hosting the <see cref="EgressDaemonMetrics"/> header and
/// indexing the latest <see cref="MetricSnapshotFrame"/> across metric IDs using double-buffered atomic index publication.
/// </summary>
public sealed unsafe class LatestMetricStore : IDisposable
{
    public const int MaxMetricTypes = MetricSlabLayout.MaxMetricTypes;
    private const nuint _cacheLineAlignment = 64;
    private const int _defaultMaxRetries = 5;

    private readonly byte* _basePtr;
    private readonly nuint _totalAllocatedBytes;
    private readonly EgressDaemonMetrics* _daemonMetricsSlot;
    private readonly MetricRegistry* _registry;
    private readonly DoubleBufferedSlot* _slots;
    private bool _isDisposed;

    /// <summary>
    /// Base pointer to the contiguous unmanaged memory block (useful for shm mapping/export).
    /// </summary>
    public byte* BasePtr => _basePtr;

    /// <summary>
    /// Total byte size of the allocated memory block (Header + Slots).
    /// </summary>
    public nuint TotalAllocatedBytes => _totalAllocatedBytes;

    /// <summary>
    /// Direct pointer to the daemon telemetry block for non-interlocked hot writes.
    /// </summary>
    public EgressDaemonMetrics* DaemonMetrics => _daemonMetricsSlot;

    public MetricRegistry* Registry => _registry;

    public DoubleBufferedSlot* SlotsPtr => _slots;

    public LatestMetricStore()
    {
        // Compute exact cache-line aligned partition sizes
        nuint headerBytes = (nuint)((sizeof(EgressDaemonMetrics) + 63) & ~63);
        _totalAllocatedBytes = headerBytes + MetricSlabLayout.TotalSlabBytes;

        // Allocate contiguous 64-byte aligned slab
        _basePtr = (byte*)NativeMemory.AlignedAlloc(_totalAllocatedBytes, _cacheLineAlignment);
        Debug.Assert(
            _basePtr != null,
            "Failed to allocate aligned native memory for LatestMetricStore."
        );

        // Zeroes DaemonMetrics, MetricRegistry table, and DoubleBufferedSlots in one pass
        NativeMemory.Clear(_basePtr, _totalAllocatedBytes);

        // Partition layout
        _daemonMetricsSlot = (EgressDaemonMetrics*)_basePtr;

        byte* metrBase = _basePtr + headerBytes;

        // Zero-write initialization: TablePtr is dynamically resolved at metrBase + 64
        _registry = MetricRegistry.Format(metrBase);
        _slots = (DoubleBufferedSlot*)(metrBase + MetricSlabLayout.RegistryBytes);

        // Initialize slot states: ActiveIndex = -1 (unoccupied), Sequence = 0 (quiescent even)
        for (int i = 0; i < MaxMetricTypes; i++)
        {
            _slots[i].ActiveIndex = -1;
            _slots[i].Sequence = 0;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void UpdateBatch(MetricSnapshotFrame* frames, int count)
    {
        UpdateBatchRaw(_slots, _registry, MaxMetricTypes, frames, count);
    }

    /// <summary>
    /// Point-lookup using local Seqlock validation without referencing Observability.Reader.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryReadMetric(uint metricTypeId, MetricSnapshotFrame* dest)
    {
        Debug.Assert(dest != null, "Destination frame pointer cannot be null.");

        if (!_registry->TryGetSlot(metricTypeId, out int slotIdx))
            return false;

        DoubleBufferedSlot* slot = _slots + slotIdx;

        for (int retry = 0; retry < _defaultMaxRetries; retry++)
        {
            int seq1 = Volatile.Read(ref slot->Sequence);

            // Odd sequence indicates a writer is actively mutating inactive buffer
            if ((seq1 & 1) != 0)
            {
                Thread.SpinWait(1 << Math.Min(retry, 3));
                continue;
            }

            int active1 = Volatile.Read(ref slot->ActiveIndex);
            if (active1 < 0)
                return false;

            Thread.MemoryBarrier();

            MetricSnapshotFrame* src = (active1 == 1) ? &slot->BufferB : &slot->BufferA;
            CopyFrame(src, dest);

            Thread.MemoryBarrier();

            int seq2 = Volatile.Read(ref slot->Sequence);

            if (seq1 == seq2 && (seq2 & 1) == 0 && Volatile.Read(ref slot->ActiveIndex) == active1)
            {
                return true;
            }

            Thread.SpinWait(1 << Math.Min(retry, 3));
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void UpdateBatchRaw(
        DoubleBufferedSlot* slots,
        MetricRegistry* registry,
        int maxTypes,
        MetricSnapshotFrame* frames,
        int count
    )
    {
        if (slots == null || registry == null || frames == null || count <= 0 || maxTypes <= 0)
            return;

        int limit = Math.Min(maxTypes, MaxMetricTypes);

        for (int i = 0; i < count; i++)
        {
            ref readonly var frame = ref frames[i];
            uint typeId = frame.MetricTypeId;
            if (typeId == 0)
                continue;

            int slotIdx = registry->RegisterOrGetSlot(typeId);
            if ((uint)slotIdx >= (uint)limit)
                continue;

            DoubleBufferedSlot* target = slots + slotIdx;

            int active = Volatile.Read(ref target->ActiveIndex);
            int inactive = (active == 0) ? 1 : 0; // Ping-pong toggle
            int seq = Volatile.Read(ref target->Sequence);

            // Mark Odd: Writer entering mutation section
            Volatile.Write(ref target->Sequence, seq + 1);
            Thread.MemoryBarrier();

            // Populate inactive buffer
            if (inactive == 1)
                target->BufferB = frame;
            else
                target->BufferA = frame;

            // Store-Store release barrier ensures all 80 bytes are visible
            Thread.MemoryBarrier();

            // Publish active selector
            Volatile.Write(ref target->ActiveIndex, inactive);

            // Mark Even: Quiescent state published
            Volatile.Write(ref target->Sequence, seq + 2);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CopyFrame(MetricSnapshotFrame* source, MetricSnapshotFrame* destination)
    {
        ulong* src = (ulong*)source;
        ulong* dst = (ulong*)destination;

        dst[0] = src[0];
        dst[1] = src[1];
        dst[2] = src[2];
        dst[3] = src[3];
        dst[4] = src[4];
        dst[5] = src[5];
        dst[6] = src[6];
        dst[7] = src[7];
        dst[8] = src[8];
        dst[9] = src[9];
    }

    public void Dispose()
    {
        if (_isDisposed)
            return;

        _isDisposed = true;
        if (_basePtr != null)
        {
            NativeMemory.AlignedFree(_basePtr);
        }
    }
}
