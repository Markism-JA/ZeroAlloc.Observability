using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Memory.Collections.CircularWindow;
using Observability.Core.Egress;
using Observability.Core.Events;
using Observability.Reader.Discovery;
using Platform.Memory.Shared;

namespace Observability.Reader.Tests.Fixtures;

public sealed unsafe class MockTelemetrySegment : IDisposable
{
    private const nuint RingHeaderSize = 64;
    private const nuint Alignment = 64;
    private const int MaxDrivers = 64;

    public byte* BasePointer { get; private set; }
    public nuint TotalByteLength { get; private set; }
    public SharedMemorySuperblock* Superblock => (SharedMemorySuperblock*)BasePointer;

    public int DevtCapacity { get; }
    public int EvntCapacity { get; }
    public int MetricSlotCount { get; }
    public int DriverSlotCount => MaxDrivers;

    public MockTelemetrySegment(
        uint nodeId = 1,
        uint magic = MemDefaults.DefaultExpectedMagic,
        uint abiVersion = MemDefaults.DefaultExpectedAbiVersion,
        int devtCapacity = 128,
        int evntCapacity = 1024,
        int metricSlotCount = MetricSlabLayout.MaxMetricTypes
    )
    {
        if (!BitOperations.IsPow2((uint)devtCapacity))
            throw new ArgumentException(
                "DEVT capacity must be a power of two.",
                nameof(devtCapacity)
            );
        if (!BitOperations.IsPow2((uint)evntCapacity))
            throw new ArgumentException(
                "EVNT capacity must be a power of two.",
                nameof(evntCapacity)
            );

        DevtCapacity = devtCapacity;
        EvntCapacity = evntCapacity;
        MetricSlotCount = metricSlotCount;

        // Calculate partition byte footprints
        nuint daemSize = Align((nuint)sizeof(EgressDaemonMetrics), Alignment);
        nuint devtSize = Align(
            RingHeaderSize + (nuint)(devtCapacity * sizeof(DaemonDiagnosticEvent)),
            Alignment
        );
        nuint drvmSize = Align((nuint)(MaxDrivers * sizeof(EgressDriverMetrics)), Alignment);
        nuint metrSize = Align(MetricSlabLayout.TotalSlabBytes, Alignment);
        nuint evntSize = Align(
            RingHeaderSize + (nuint)(evntCapacity * sizeof(CircularWindowSlot<EventEnvelope>)),
            Alignment
        );

        nuint superblockSize = Align(SharedMemorySuperblock.SuperblockSize, Alignment);
        TotalByteLength = superblockSize + daemSize + devtSize + drvmSize + metrSize + evntSize;

        BasePointer = (byte*)NativeMemory.AlignedAlloc(TotalByteLength, Alignment);
        NativeMemory.Clear(BasePointer, TotalByteLength);

        // Initialize Superblock
        Superblock->Magic = magic;
        Superblock->AbiVersion = abiVersion;
        Superblock->NodeId = (ushort)nodeId;
        Superblock->TotalByteLength = TotalByteLength;
        Superblock->State = (uint)SharedMemoryState.Ready;
        Superblock->CreatedTimestampTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        Superblock->HeartbeatTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        Superblock->RegionCount = 5;

        SharedMemoryRegionEntry* regions = Superblock->GetRegionEntries();
        nuint currentOffset = superblockSize;

        // 1. DAEM
        regions[0] = new SharedMemoryRegionEntry
        {
            Tag = SharedMemSegments.DaemonMetrics,
            Offset = currentOffset,
            Length = (nuint)sizeof(EgressDaemonMetrics),
            Alignment = (ushort)Alignment,
        };
        currentOffset += daemSize;

        // 2. DEVT
        regions[1] = new SharedMemoryRegionEntry
        {
            Tag = SharedMemSegments.DaemonEvents,
            Offset = currentOffset,
            Length = RingHeaderSize + (nuint)(devtCapacity * sizeof(DaemonDiagnosticEvent)),
            Alignment = (ushort)Alignment,
        };
        currentOffset += devtSize;

        // 3. DRVM
        regions[2] = new SharedMemoryRegionEntry
        {
            Tag = SharedMemSegments.DriverMetrics,
            Offset = currentOffset,
            Length = (nuint)(MaxDrivers * sizeof(EgressDriverMetrics)),
            Alignment = (ushort)Alignment,
        };
        currentOffset += drvmSize;

        // 4. METR
        regions[3] = new SharedMemoryRegionEntry
        {
            Tag = SharedMemSegments.MetricSlab,
            Offset = currentOffset,
            Length = MetricSlabLayout.TotalSlabBytes,
            Alignment = (ushort)Alignment,
        };
        currentOffset += metrSize;

        // 5. EVNT
        regions[4] = new SharedMemoryRegionEntry
        {
            Tag = SharedMemSegments.EventWindow,
            Offset = currentOffset,
            Length =
                RingHeaderSize + (nuint)(evntCapacity * sizeof(CircularWindowSlot<EventEnvelope>)),
            Alignment = (ushort)Alignment,
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static nuint Align(nuint size, nuint alignment) =>
        (size + (alignment - 1)) & ~(alignment - 1);

    public void Dispose()
    {
        if (BasePointer != null)
        {
            NativeMemory.AlignedFree(BasePointer);
            BasePointer = null;
        }
    }
}
