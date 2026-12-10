using System.Runtime.InteropServices;
using Platform.Memory.Shared;

namespace Observability.Reader.Discovery;

/// <summary>
/// Pre-resolved byte offsets and lengths for all required FourCC partitions in shared memory.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 8)]
public struct NodePartitionMap
{
    public SharedMemoryRegionEntry DaemonMetrics; // DAEM
    public SharedMemoryRegionEntry DaemonEvents; // DEVT
    public SharedMemoryRegionEntry DriverMetrics; // DRVM
    public SharedMemoryRegionEntry MetricSlab; // METR
    public SharedMemoryRegionEntry EventWindow; // EVNT

    public const byte FlagDaem = 1 << 0;
    public const byte FlagDevt = 1 << 1;
    public const byte FlagDrvm = 1 << 2;
    public const byte FlagMetr = 1 << 3;
    public const byte FlagEvnt = 1 << 4;

    public const byte AllRequiredFlags = FlagDaem | FlagDevt | FlagDrvm | FlagMetr | FlagEvnt;
}
