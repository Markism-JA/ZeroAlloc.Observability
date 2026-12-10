namespace Observability.Reader.Discovery;

public enum NodeLivenessState : byte
{
    Active = 0,
    Stale = 1,
    Dead = 2,
}
