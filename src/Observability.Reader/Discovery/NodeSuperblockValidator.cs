using System.Numerics;
using System.Runtime.CompilerServices;
using Memory.Collections.CircularWindow;
using Observability.Core.Egress;
using Observability.Core.Events;
using Platform.Memory.Shared;

namespace Observability.Reader.Discovery;

/// <summary>
/// Validates shared memory superblock integrity, partition boundaries, and memory layouts.
/// Region entries must be monotonically ordered by offset and non-overlapping.
/// </summary>
public static unsafe class NodeSuperblockValidator
{
    private const nuint RingHeaderSize = 64; // Monotonic write cursor + cache line padding

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SuperblockValidationResult Validate(
        SharedMemorySuperblock* sb,
        uint expectedMagic,
        uint expectedAbiVersion,
        uint? expectedNodeId = null
    ) => Validate(sb, expectedMagic, expectedAbiVersion, expectedNodeId, out _);

    public static SuperblockValidationResult Validate(
        SharedMemorySuperblock* sb,
        uint expectedMagic,
        uint expectedAbiVersion,
        uint? expectedNodeId,
        out NodePartitionMap partitions
    )
    {
        partitions = default;

        if (sb == null)
            return SuperblockValidationResult.NullSuperblock;

        // Producer publication protocol: Volatile read of State serves as the acquire barrier
        uint state = Volatile.Read(ref sb->State);
        if (state == (uint)SharedMemoryState.Faulted)
            return SuperblockValidationResult.Faulted;
        if (state == (uint)SharedMemoryState.TornDown)
            return SuperblockValidationResult.TornDown;
        if (state != (uint)SharedMemoryState.Ready)
            return SuperblockValidationResult.NotReady;

        if (sb->Magic != expectedMagic)
            return SuperblockValidationResult.InvalidMagic;

        if (sb->AbiVersion != expectedAbiVersion)
            return SuperblockValidationResult.AbiVersionMismatch;

        if (expectedNodeId.HasValue && sb->NodeId != expectedNodeId.Value)
            return SuperblockValidationResult.NodeIdMismatch;

        if (sb->TotalByteLength < SharedMemorySuperblock.SuperblockSize)
            return SuperblockValidationResult.InvalidTotalLength;

        ushort regionCount = sb->RegionCount;
        if (regionCount is 0 or > SharedMemorySuperblock.MaxRegions)
            return SuperblockValidationResult.CorruptedPartitions;

        SharedMemoryRegionEntry* entries = sb->GetRegionEntries();
        nuint lastOffset = SharedMemorySuperblock.SuperblockSize;
        byte discoveredFlags = 0;

        for (int i = 0; i < regionCount; i++)
        {
            ref readonly var entry = ref entries[i];

            // Invariant: Monotonically increasing offsets and overflow-safe boundary checks
            if (entry.Offset < lastOffset)
                return SuperblockValidationResult.CorruptedPartitions;

            if (
                entry.Offset > sb->TotalByteLength
                || entry.Length > sb->TotalByteLength - entry.Offset
            )
                return SuperblockValidationResult.CorruptedPartitions;

            if (entry.Alignment < 8 || (entry.Offset % entry.Alignment) != 0)
                return SuperblockValidationResult.CorruptedPartitions;

            uint tag = entry.Tag;

            if (tag == SharedMemSegments.DaemonMetrics)
            {
                if ((discoveredFlags & NodePartitionMap.FlagDaem) != 0)
                    return SuperblockValidationResult.CorruptedPartitions;

                if (entry.Length < (nuint)sizeof(EgressDaemonMetrics))
                    return SuperblockValidationResult.CorruptedPartitions;

                partitions.DaemonMetrics = entry;
                discoveredFlags |= NodePartitionMap.FlagDaem;
            }
            else if (tag == SharedMemSegments.DaemonEvents)
            {
                if ((discoveredFlags & NodePartitionMap.FlagDevt) != 0)
                    return SuperblockValidationResult.CorruptedPartitions;

                if (entry.Length < RingHeaderSize + (nuint)sizeof(DaemonDiagnosticEvent))
                    return SuperblockValidationResult.CorruptedPartitions;

                nuint capacity =
                    (entry.Length - RingHeaderSize) / (nuint)sizeof(DaemonDiagnosticEvent);
                if (!BitOperations.IsPow2((ulong)capacity))
                    return SuperblockValidationResult.CorruptedPartitions;

                partitions.DaemonEvents = entry;
                discoveredFlags |= NodePartitionMap.FlagDevt;
            }
            else if (tag == SharedMemSegments.DriverMetrics)
            {
                if ((discoveredFlags & NodePartitionMap.FlagDrvm) != 0)
                    return SuperblockValidationResult.CorruptedPartitions;

                // Validate that the region accommodates the maximum driver ceiling (64 slots x 64B)
                nuint minDriverBytes = (nuint)(64 * sizeof(EgressDriverMetrics));
                if (entry.Length < minDriverBytes)
                    return SuperblockValidationResult.CorruptedPartitions;

                partitions.DriverMetrics = entry;
                discoveredFlags |= NodePartitionMap.FlagDrvm;
            }
            else if (tag == SharedMemSegments.MetricSlab)
            {
                if ((discoveredFlags & NodePartitionMap.FlagMetr) != 0)
                    return SuperblockValidationResult.CorruptedPartitions;

                // Validate that the region accommodates both the 64-KiB open-addressing table and the 4096 slots
                if (entry.Length < MetricSlabLayout.TotalSlabBytes)
                    return SuperblockValidationResult.CorruptedPartitions;

                partitions.MetricSlab = entry;
                discoveredFlags |= NodePartitionMap.FlagMetr;
            }
            else if (tag == SharedMemSegments.EventWindow)
            {
                if ((discoveredFlags & NodePartitionMap.FlagEvnt) != 0)
                    return SuperblockValidationResult.CorruptedPartitions;

                nuint slotSize = (nuint)sizeof(CircularWindowSlot<EventEnvelope>);
                if (entry.Length < RingHeaderSize + slotSize)
                    return SuperblockValidationResult.CorruptedPartitions;

                nuint capacity = (entry.Length - RingHeaderSize) / slotSize;
                if (!BitOperations.IsPow2((ulong)capacity))
                    return SuperblockValidationResult.CorruptedPartitions;

                partitions.EventWindow = entry;
                discoveredFlags |= NodePartitionMap.FlagEvnt;
            }

            lastOffset = entry.Offset + entry.Length;
        }

        if (discoveredFlags != NodePartitionMap.AllRequiredFlags)
            return SuperblockValidationResult.MissingRequiredPartition;

        return SuperblockValidationResult.Valid;
    }
}
