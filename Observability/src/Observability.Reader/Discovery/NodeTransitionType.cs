namespace Observability.Reader.Discovery;

public enum NodeTransitionType : byte
{
    None = 0,
    Attached = 1,
    BecameStale = 2,
    BecameDead = 3,
    Detached = 4,
}
