namespace Observability.Runtime.Egress.Engine;

[Flags]
public enum EgressDaemonFlags : ushort
{
    None = 0,
    Running = 1 << 0,
    RingSaturated = 1 << 1,
    DriverDegraded = 1 << 2,
    CircuitBreakerTripped = 1 << 3,
}
