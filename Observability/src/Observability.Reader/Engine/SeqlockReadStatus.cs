namespace Observability.Reader.Engine;

public enum SeqlockReadStatus : byte
{
    Success = 0,
    NullSource = 1,
    TornReadConflict = 2,
    WriterActiveOrCrashed = 3,
}
