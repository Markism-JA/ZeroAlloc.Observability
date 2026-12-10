namespace Observability.Core.Egress;

public static class MetricSlabLayout
{
    public const int MaxMetricTypes = 4096;
    public const int RegistryByteCount = 64 * 1024; // 65,536 bytes (const int)
    public const int EntrySize = 8;
    public const int RegistryTableBytes = 8192 * EntrySize; // 65,472 bytes (const int)

    public const nuint RegistryBytes = RegistryByteCount;
    public const nuint SlotsBytes = MaxMetricTypes * DoubleBufferedSlot.Size;
    public const nuint TotalSlabBytes = RegistryBytes + SlotsBytes;
}
