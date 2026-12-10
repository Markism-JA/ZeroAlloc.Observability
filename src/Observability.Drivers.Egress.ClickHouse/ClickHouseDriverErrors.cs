namespace Observability.Drivers.Egress.ClickHouse;

/// <summary>
/// Domain error codes for ClickHouseStoreDriver (Range: 0x0200 - 0x02FF).
/// </summary>
public static class ClickHouseDriverErrors
{
    public const int NullContext = 0x0201; // 513
    public const int OutboundRingFull = 0x0202; // 514
    public const int SocketConnectFailed = 0x0203; // 515
    public const int NonSuccessStatusCode = 0x0204; // 516
    public const int SlabCorrupt = 0x0205; // 517
}
