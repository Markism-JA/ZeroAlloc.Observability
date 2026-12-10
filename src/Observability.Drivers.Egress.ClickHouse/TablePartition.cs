using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Memory.Collections.Spsc;

namespace Observability.Drivers.Egress.ClickHouse;

[StructLayout(LayoutKind.Sequential)]
public unsafe struct TablePartition
{
    public const int SlabsPerTable = 4;
    private const int SlabMask = SlabsPerTable - 1;

    public byte* PathUtf8;
    public int PathLength;
    public int ActiveSlabIndex;
    public byte* SlabMemoryBlock;
    public nuint TotalMemoryBytes;

    public fixed ulong SlabPointers[SlabsPerTable];

    public readonly PartitionSlab* CurrentSlab
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (PartitionSlab*)SlabPointers[ActiveSlabIndex & SlabMask];
    }

    public static TablePartition* Allocate(
        byte* pathUtf8,
        int pathLength,
        int slabCapacityBytes = 64 * 1024
    )
    {
        var partition = (TablePartition*)
            NativeMemory.AlignedAlloc((nuint)sizeof(TablePartition), 64);
        NativeMemory.Clear(partition, (nuint)sizeof(TablePartition));

        partition->PathUtf8 = pathUtf8;
        partition->PathLength = pathLength;
        partition->ActiveSlabIndex = 0;

        int singleSlabSize = PartitionSlab.HeadroomBytes + slabCapacityBytes;
        partition->TotalMemoryBytes = (nuint)(SlabsPerTable * singleSlabSize);
        partition->SlabMemoryBlock = (byte*)
            NativeMemory.AlignedAlloc(partition->TotalMemoryBytes, 64);
        NativeMemory.Clear(partition->SlabMemoryBlock, partition->TotalMemoryBytes);

        long now = Stopwatch.GetTimestamp();

        for (int i = 0; i < SlabsPerTable; i++)
        {
            byte* pBase = partition->SlabMemoryBlock + (i * singleSlabSize);
            var slab = (PartitionSlab*)NativeMemory.AlignedAlloc((nuint)sizeof(PartitionSlab), 64);

            *slab = new PartitionSlab
            {
                BasePointer = pBase,
                WriteCursor = pBase + PartitionSlab.HeadroomBytes,
                PathUtf8 = pathUtf8,
                PathLength = pathLength,
                CapacityBytes = slabCapacityBytes,
                BytesWritten = 0,
                RowCount = 0,
                LastFlushTimestamp = now,
            };

            partition->SlabPointers[i] = (ulong)slab;
        }

        return partition;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TrySealAndRotate(NativeSpscRing<BatchTicket>* outboundRing, long now)
    {
        PartitionSlab* slab = CurrentSlab;
        if (!slab->HasData)
            return true;

        PartitionSlab* nextSlab = (PartitionSlab*)SlabPointers[(ActiveSlabIndex + 1) & SlabMask];
        if (nextSlab->HasData)
        {
            // Backpressure: All 4 slabs are currently filled / in flight to the socket
            return false;
        }

        if (!outboundRing->TryGetWritePointer(out BatchTicket* ticket))
        {
            return false;
        }

        *ticket = new BatchTicket(
            slab: slab,
            pathUtf8: PathUtf8,
            pathLength: PathLength,
            payloadBytes: slab->BytesWritten,
            itemCount: slab->RowCount
        );
        outboundRing->CommitWrite();

        ActiveSlabIndex++;
        CurrentSlab->Reset(now);
        return true;
    }

    public static void Free(TablePartition* partition)
    {
        if (partition == null)
            return;

        for (int i = 0; i < SlabsPerTable; i++)
        {
            var slab = (PartitionSlab*)partition->SlabPointers[i];
            if (slab != null)
                NativeMemory.AlignedFree(slab);
        }

        if (partition->SlabMemoryBlock != null)
        {
            NativeMemory.AlignedFree(partition->SlabMemoryBlock);
        }

        NativeMemory.AlignedFree(partition);
    }
}
