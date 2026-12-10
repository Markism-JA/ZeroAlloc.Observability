using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Observability.Client.Metrics;

/// <summary>
/// A 128-byte, cache-aligned, self-describing sequence lock (Seqlock) storage slot
/// for single-writer, multi-reader metric snapshots.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = SlotSize)]
public unsafe struct MetricSnapshotSlot
{
    public const int HeaderSize = 64;
    public const int PayloadCapacity = 64;
    public const int SlotSize = 128;

    #region Cache Line 0: Control Plane (Offsets 0–63)

    /// <summary>
    /// Monotonic transaction sequence counter. Even = consistent, Odd = writer active.
    /// Active valid states start at &gt;= 2.
    /// </summary>
    [FieldOffset(0)]
    public uint Sequence;

    /// <summary>
    /// 32-bit registered metric type identifier mapped to schema catalog.
    /// </summary>
    [FieldOffset(4)]
    public uint MetricTypeId;

    /// <summary>
    /// Origin client session or logical node identifier.
    /// </summary>
    [FieldOffset(8)]
    public ushort ClientId;

    /// <summary>
    /// Exact byte size of the payload struct stored in Cache Line 1 (must be &lt;= 64).
    /// </summary>
    [FieldOffset(10)]
    public ushort PayloadSize;

    /// <summary>
    /// Origin execution lane ID (0 = Sim, 1 = Network, 0xFF = OutOfBand).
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
    /// Nanosecond monotonic timestamp when this slot was last written.
    /// </summary>
    [FieldOffset(16)]
    public long LastUpdatedNs;

    #endregion

    #region Cache Line 1: Data Plane (Offsets 64–127)

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte* GetPayloadPtr(MetricSnapshotSlot* slot) => (byte*)slot + HeaderSize;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte* GetPayloadPtr()
    {
        fixed (MetricSnapshotSlot* ptr = &this)
        {
            return (byte*)ptr + HeaderSize;
        }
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
        return ref *(T*)((byte*)slot + HeaderSize);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref T As<T>()
        where T : unmanaged
    {
        fixed (MetricSnapshotSlot* ptr = &this)
        {
            return ref As<T>(ptr);
        }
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

    #region Timestamp Utility

    /// <summary>
    /// Standard fallback for sampling monotonic nanoseconds across both netstandard2.1 and modern .NET runtimes.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long GetTimestampNs()
    {
        long ticks = Stopwatch.GetTimestamp();
        return (long)((double)ticks * (1_000_000_000.0 / Stopwatch.Frequency));
    }

    #endregion

    #region Writer API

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

        slot->Sequence = 2; // Active valid state starts at 2
        slot->MetricTypeId = metricTypeId;
        slot->PayloadSize = (ushort)sizeof(T);
        slot->ClientId = nodeId;
        slot->HighwayId = highwayId;
        slot->Flags = (byte)MetricSlotFlags.Active;
        slot->LastUpdatedNs = 0;
    }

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

        // Sequence becomes ODD (Writer active)
        Volatile.Write(ref slot->Sequence, seq + 1);
        Thread.MemoryBarrier();

        slot->LastUpdatedNs = timestampNs;

        // Pure unmanaged dereferenced assignment (no Unsafe.Write needed)
        *(T*)((byte*)slot + HeaderSize) = value;

        // Sequence becomes EVEN (Consistent snapshot committed)
        Thread.MemoryBarrier();
        Volatile.Write(ref slot->Sequence, seq + 2);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Write<T>(in T value, long timestampNs)
        where T : unmanaged
    {
        fixed (MetricSnapshotSlot* ptr = &this)
        {
            Write(ptr, in value, timestampNs);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Set<T>(in T value)
        where T : unmanaged
    {
        Write(in value, GetTimestampNs());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Set<T>(in T value, long timestampNs)
        where T : unmanaged
    {
        Write(in value, timestampNs);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MetricWriteScope<T> Write<T>()
        where T : unmanaged => OpenWrite<T>(GetTimestampNs());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MetricWriteScope<T> Write<T>(long timestampNs)
        where T : unmanaged => OpenWrite<T>(timestampNs);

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
        where T : unmanaged => OpenWrite<T>(slot, GetTimestampNs());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MetricWriteScope<T> OpenWrite<T>(long timestampNs)
        where T : unmanaged
    {
        fixed (MetricSnapshotSlot* ptr = &this)
        {
            return OpenWrite<T>(ptr, timestampNs);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MetricWriteScope<T> OpenWrite<T>()
        where T : unmanaged
    {
        fixed (MetricSnapshotSlot* ptr = &this)
        {
            return OpenWrite<T>(ptr, GetTimestampNs());
        }
    }

    #endregion

    #region Reader API (Lock-Free, Non-Blocking)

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
        fixed (MetricSnapshotSlot* ptr = &this)
        {
            return BeginRead(ptr);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool ValidateRead(MetricSnapshotSlot* slot, uint startSequence)
    {
        Thread.MemoryBarrier();
        uint endSequence = Volatile.Read(ref slot->Sequence);

        const byte validReadMask = (byte)MetricSlotFlags.Active | (byte)MetricSlotFlags.Draining;

        return startSequence >= 2
            && (startSequence & 1) == 0
            && endSequence == startSequence
            && (Volatile.Read(ref slot->Flags) & validReadMask) != 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ValidateRead(uint startSequence)
    {
        fixed (MetricSnapshotSlot* ptr = &this)
        {
            return ValidateRead(ptr, startSequence);
        }
    }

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

            // Pure unmanaged load directly from the typed pointer (no Unsafe.Read needed)
            snapshot = *(T*)((byte*)slot + HeaderSize);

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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryRead<T>(out T snapshot, int maxRetries = 16)
        where T : unmanaged
    {
        fixed (MetricSnapshotSlot* ptr = &this)
        {
            return TryRead(ptr, out snapshot, maxRetries);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MetricSlotMetadata GetMetadata()
    {
        fixed (MetricSnapshotSlot* ptr = &this)
        {
            return new MetricSlotMetadata(
                ptr->MetricTypeId,
                ptr->ClientId,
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
