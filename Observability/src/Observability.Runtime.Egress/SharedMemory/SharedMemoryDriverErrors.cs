using Observability.Runtime.Egress.Drivers;

namespace Observability.Runtime.Egress.SharedMemory;

/// <summary>
/// Domain error codes for <see cref="SharedMemoryStoreDriver"/> (Range: 0x0100 - 0x01FF).
/// </summary>
public static class SharedMemoryDriverErrors
{
    public const int NullContext = 257;
    public const int NullBatchData = 258;
    public const int CursorCorrupted = 259;
}
