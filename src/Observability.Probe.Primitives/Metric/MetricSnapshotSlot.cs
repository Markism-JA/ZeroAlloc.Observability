using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Platform.Time;

namespace Observability.Probe.Primitives.Metric;

/// <summary>
/// A 128-byte, cache-aligned, self-describing sequence lock (Seqlock) storage slot
/// for single-writer, multi-reader metric snapshots.
/// </summary>
/// <remarks>
/// <para>
/// <b>Cache Line 0 (Bytes 0–63) - Control Plane:</b><br/>
/// Contains transaction synchronization, lifecycle flags, origin routing coordinates,
/// and metric type metadata.
/// </para>
/// <para>
/// <b>Cache Line 1 (Bytes 64–127) - Data Plane:</b><br/>
/// Dedicated 64-byte payload region. Completely isolated from Cache Line 0 writes
/// to eliminate L1 cache invalidation contention between writer updates and reader copies.
/// </para>
/// </remarks>
[StructLayout(LayoutKind.Explicit, Size = SlotSize)]
public unsafe struct MetricSnapshotSlot
{
    public const int HeaderSize = 64;
    public const int PayloadCapacity = 64;
    public const int SlotSize = 128;

    #region Cache Line 0: Control Plane (Offsets 0–63)

    /// <summary>
    /// Monotonic transaction sequence counter. Even = consistent, Odd = writer active.
    /// Sequence 0 is reserved as uninitialized/tombstoned. Active valid slots start at >= 2.
    /// </summary>
    [FieldOffset(0)]
    public uint Sequence;

    /// <summary>
    /// 32-bit registered metric type identifier mapped to the schema registry.
    /// </summary>
    [FieldOffset(4)]
    public uint MetricTypeId;

    /// <summary>
    /// Origin cluster node address.
    /// </summary>
    [FieldOffset(8)]
    public ushort NodeId;

    /// <summary>
    /// Exact byte size of the payload struct stored in Cache Line 1 (must be &lt;= 64).
    /// </summary>
    [FieldOffset(10)]
    public ushort PayloadSize;

    /// <summary>
    /// Origin execution lane ID (0–254) or 0xFF for non-worker threads.
    /// </summary>
    [FieldOffset(12)]
    public byte HighwayId;

    /// <summary>
    /// Status flags: Bit 0 = Active, Bit 1 = Draining, Bit 2 = Disabled.
    /// </summary>
    [FieldOffset(13)]
    public byte Flags;

    [FieldOffset(14)]
    private fixed byte _reserved[2];

    /// <summary>
    /// Nanosecond timestamp when this slot was last written.
    /// Written inside the Seqlock fence.
    /// </summary>
    [FieldOffset(16)]
    public long LastUpdatedNs;

    #endregion

    #region Cache Line 1: Data Plane (Offsets 64–127)

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte* GetPayloadPtr(MetricSnapshotSlot* slot)
    {
        return (byte*)slot + HeaderSize;
    }

    /// <summary>
    /// Gets a typed reference to the payload data residing on Cache Line 1.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte* GetPayloadPtr()
    {
        return (byte*)Unsafe.AsPointer(ref this) + HeaderSize;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref T As<T>(MetricSnapshotSlot* slot)
        where T : unmanaged
    {
#if DEBUG
        if (sizeof(T) > PayloadCapacity)
        {
            ThrowPayloadTooLarge(typeof(T).Name, sizeof(T));
        }
#endif
        return ref Unsafe.AsRef<T>((byte*)slot + HeaderSize);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref T As<T>()
        where T : unmanaged
    {
        return ref As<T>((MetricSnapshotSlot*)Unsafe.AsPointer(ref this));
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowPayloadTooLarge(string typeName, int size)
    {
        throw new ArgumentOutOfRangeException(
            typeName,
            $"Metric struct '{typeName}' size ({size}B) exceeds 64-byte payload capacity."
        );
    }

    #endregion

    #region Writer API

    /// <summary>
    /// Initializes control-plane metadata and binds the payload type layout at startup.
    /// </summary>
    public static void Initialize<T>(
        MetricSnapshotSlot* slot,
        uint metricTypeId,
        ushort nodeId,
        byte highwayId
    )
        where T : unmanaged
    {
        if (sizeof(T) > PayloadCapacity)
        {
            ThrowPayloadTooLarge(typeof(T).Name, sizeof(T));
        }

        // Active valid state starts at 2 (even, initialized)
        slot->Sequence = 2;
        slot->MetricTypeId = metricTypeId;
        slot->PayloadSize = (ushort)sizeof(T);
        slot->NodeId = nodeId;
        slot->HighwayId = highwayId;
        slot->Flags = (byte)MetricSlotFlags.Active;
        slot->LastUpdatedNs = 0;
    }

    /// <summary>
    /// Direct by-value write with an explicit timestamp.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Write<T>(MetricSnapshotSlot* slot, in T value, long timestampNs)
        where T : unmanaged
    {
#if DEBUG
        if (sizeof(T) > PayloadCapacity)
        {
            ThrowPayloadTooLarge(typeof(T).Name, sizeof(T));
        }
#endif
        uint seq = Volatile.Read(ref slot->Sequence);

        Volatile.Write(ref slot->Sequence, seq + 1);
        Thread.MemoryBarrier();

        slot->LastUpdatedNs = timestampNs;
        Unsafe.Write((byte*)slot + HeaderSize, value);

        Thread.MemoryBarrier();
        Volatile.Write(ref slot->Sequence, seq + 2);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Write<T>(in T value, long timestampNs)
        where T : unmanaged
    {
        Write((MetricSnapshotSlot*)Unsafe.AsPointer(ref this), in value, timestampNs);
    }

    /// <summary>
    /// Convenience write sampling current hardware TSC nanoseconds.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Set<T>(in T value)
        where T : unmanaged
    {
        Write(in value, NativeTsc.NowNs());
    }

    /// <summary>
    /// High throughput write reusing a pre-sampled frame/tick timestamp.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Set<T>(in T value, long timestampNs)
        where T : unmanaged
    {
        Write(in value, timestampNs);
    }

    /// <summary>
    /// Opens an RAII write scope with auto-sampled TSC nanoseconds.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MetricWriteScope<T> Write<T>()
        where T : unmanaged
    {
        return OpenWrite<T>(NativeTsc.NowNs());
    }

    /// <summary>
    /// Opens an RAII write scope with a pre-sampled timestamp.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MetricWriteScope<T> Write<T>(long timestampNs)
        where T : unmanaged
    {
        return OpenWrite<T>(timestampNs);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static MetricWriteScope<T> OpenWrite<T>(MetricSnapshotSlot* slot, long timestampNs)
        where T : unmanaged
    {
#if DEBUG
        if (sizeof(T) > PayloadCapacity)
        {
            ThrowPayloadTooLarge(typeof(T).Name, sizeof(T));
        }
#endif
        return new MetricWriteScope<T>(slot, timestampNs);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static MetricWriteScope<T> OpenWrite<T>(MetricSnapshotSlot* slot)
        where T : unmanaged
    {
        return OpenWrite<T>(slot, NativeTsc.NowNs());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MetricWriteScope<T> OpenWrite<T>(long timestampNs)
        where T : unmanaged
    {
        return OpenWrite<T>((MetricSnapshotSlot*)Unsafe.AsPointer(ref this), timestampNs);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MetricWriteScope<T> OpenWrite<T>()
        where T : unmanaged
    {
        return OpenWrite<T>((MetricSnapshotSlot*)Unsafe.AsPointer(ref this), NativeTsc.NowNs());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Mutate<T>(long timestampNs, delegate* <ref T, void> mutator)
        where T : unmanaged
    {
        using var scope = OpenWrite<T>(timestampNs);
        mutator(ref scope.Value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Mutate<T>(delegate* <ref T, void> mutator)
        where T : unmanaged
    {
        using var scope = OpenWrite<T>(NativeTsc.NowNs());
        mutator(ref scope.Value);
    }

    #endregion

    #region Reader API (Lock-Free, Non-Blocking)

    /// <summary>
    /// Captures the initial sequence counter with acquire semantics.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint BeginRead(MetricSnapshotSlot* slot)
    {
        uint seq = Volatile.Read(ref slot->Sequence);
        Thread.MemoryBarrier();
        return seq;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint BeginRead()
    {
        return BeginRead((MetricSnapshotSlot*)Unsafe.AsPointer(ref this));
    }

    /// <summary>
    /// Validates consistent completion of a read pass without writer or lifecycle interference.
    /// Zero hardware fence overhead on x86/x64.
    /// </summary>
    /// <param name="slot">The pointer to the metric slot.</param>
    /// <param name="startSequence">The sequence counter captured by <see cref="BeginRead()"/>.</param>
    /// <returns><c>true</c> if the read was consistent; <c>false</c> if torn and must be retried.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool ValidateRead(MetricSnapshotSlot* slot, uint startSequence)
    {
        Thread.MemoryBarrier();
        uint endSequence = Volatile.Read(ref slot->Sequence);

        // Accept both Active (1) and Draining (2) states
        const byte validReadMask = (byte)MetricSlotFlags.Active | (byte)MetricSlotFlags.Draining;

        return startSequence >= 2
            && (startSequence & 1) == 0
            && endSequence == startSequence
            && (Volatile.Read(ref slot->Flags) & validReadMask) != 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ValidateRead(uint startSequence)
    {
        return ValidateRead((MetricSnapshotSlot*)Unsafe.AsPointer(ref this), startSequence);
    }

    /// <summary>
    /// Safely extracts a consistent snapshot copy without hanging or allocating.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryRead<T>(MetricSnapshotSlot* slot, out T snapshot, int maxRetries = 16)
        where T : unmanaged
    {
#if DEBUG
        if (sizeof(T) > PayloadCapacity)
        {
            ThrowPayloadTooLarge(typeof(T).Name, sizeof(T));
        }
#endif
        for (int retry = 0; retry < maxRetries; retry++)
        {
            uint startSeq = Volatile.Read(ref slot->Sequence);

            if (startSeq < 2 || (startSeq & 1) != 0)
            {
                Thread.SpinWait(1);
                continue;
            }

            Thread.MemoryBarrier();

            snapshot = Unsafe.Read<T>((byte*)slot + HeaderSize);

            Thread.MemoryBarrier();

            uint endSeq = Volatile.Read(ref slot->Sequence);

            const byte validReadMask =
                (byte)MetricSlotFlags.Active | (byte)MetricSlotFlags.Draining;
            if (startSeq == endSeq && (Volatile.Read(ref slot->Flags) & validReadMask) != 0)
            {
                return true;
            }

            Thread.SpinWait(1);
        }

        snapshot = default;
        return false;
    }

    /// <summary>
    /// Inspects Cache Line 0 control-plane metadata without touching payload memory.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryRead<T>(out T snapshot, int maxRetries = 16)
        where T : unmanaged
    {
        return TryRead((MetricSnapshotSlot*)Unsafe.AsPointer(ref this), out snapshot, maxRetries);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MetricSlotMetadata GetMetadata()
    {
        fixed (MetricSnapshotSlot* ptr = &this)
        {
            return new MetricSlotMetadata(
                ptr->MetricTypeId,
                ptr->NodeId,
                ptr->HighwayId,
                ptr->Flags,
                ptr->PayloadSize,
                ptr->Sequence,
                ptr->LastUpdatedNs
            );
        }
    }

    #endregion
}
