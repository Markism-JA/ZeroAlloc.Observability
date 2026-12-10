namespace Observability.Reader.Discovery;

public enum SuperblockValidationResult : byte
{
    Valid = 0,
    NullSuperblock = 1,
    InvalidMagic = 2,
    AbiVersionMismatch = 3,
    NodeIdMismatch = 4,
    NotReady = 5,
    Faulted = 6,
    TornDown = 7,
    CorruptedPartitions = 8,
    InvalidTotalLength = 9,
    MissingRequiredPartition = 10,
}
