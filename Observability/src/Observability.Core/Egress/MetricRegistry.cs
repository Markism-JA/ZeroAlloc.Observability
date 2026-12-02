using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Observability.Core.Egress;

/// <summary>
/// Flat open-addressing table translating 32-bit FNV-1a MetricTypeIds
/// into dense physical slab slot indices [0..4095] directly inside shared memory.
/// Total size: exactly 65,536 bytes (64 KiB) = 64-byte header + (8,192 * 8-byte entries).
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = MetricSlabLayout.RegistryByteCount)]
public unsafe struct MetricRegistry
{
    public const int TableCapacity = 8192; // 2x MaxMetricTypes <= 50% load factor
    private const int _tableMask = TableCapacity - 1;

    [StructLayout(LayoutKind.Sequential, Pack = 4, Size = MetricSlabLayout.EntrySize)]
    public struct Entry
    {
        public uint MetricTypeId;
        public int SlotIndex;
    }

    #region Header Section (0 ... 3)

    [FieldOffset(0)]
    public int AllocatedCount;

    [FieldOffset(4)]
    private fixed byte _reserved[60];

    #endregion"

    #region Entries Section (64 .. 65,535)

    [FieldOffset(64)]
    public fixed byte TableBuffer[MetricSlabLayout.RegistryTableBytes]; // 8192 * 8 = 65,472 bytes
    #endregion

    public int RegisteredCount => Volatile.Read(ref AllocatedCount);

    /// <summary>
    /// Gets a direct typed pointer to the 8,192-entry table at offset 64.
    /// Pure offset arithmetic - performs zero memory writes.
    /// </summary>
    public Entry* TablePtr
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (Entry*)((byte*)Unsafe.AsPointer(ref this) + 64);
    }

    /// <summary>
    /// Formats the registry in shared memory on the writer side.
    /// Requires ReadWrite mapping.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static MetricRegistry* Format(byte* basePtr)
    {
        if (basePtr == null)
            return null;

        NativeMemory.Clear(basePtr, MetricSlabLayout.RegistryBytes);
        return (MetricRegistry*)basePtr;
    }

    /// <summary>
    /// Read-only binding for external readers.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static MetricRegistry* BindReadOnly(byte* basePtr)
    {
        return (MetricRegistry*)basePtr;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int RegisterOrGetSlot(uint metricTypeId)
    {
        if (metricTypeId == 0)
            return -1;

        Entry* entries = TablePtr;
        int idx = (int)(metricTypeId & _tableMask);

        while (true)
        {
            uint key = entries[idx].MetricTypeId;

            if (key == metricTypeId)
                return entries[idx].SlotIndex;

            if (key == 0)
            {
                if (AllocatedCount >= MetricSlabLayout.MaxMetricTypes)
                    return -1;

                int assignedSlot = AllocatedCount++;
                entries[idx].SlotIndex = assignedSlot;

                // Release barrier ensures SlotIndex is visible before MetricTypeId
                Thread.MemoryBarrier();
                entries[idx].MetricTypeId = metricTypeId;
                return assignedSlot;
            }

            idx = (idx + 1) & _tableMask;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetSlot(uint metricTypeId, out int slotIndex)
    {
        if (metricTypeId == 0)
        {
            slotIndex = -1;
            return false;
        }

        Entry* entries = TablePtr;
        int idx = (int)(metricTypeId & _tableMask);

        while (true)
        {
            uint key = entries[idx].MetricTypeId;

            if (key == metricTypeId)
            {
                slotIndex = entries[idx].SlotIndex;
                return true;
            }

            if (key == 0)
            {
                slotIndex = -1;
                return false;
            }

            idx = (idx + 1) & _tableMask;
        }
    }
}
