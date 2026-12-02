namespace Observability.Core.Egress;

public enum DaemonEventKind : ushort
{
    DaemonStarted = 1,
    DaemonStopped = 2,
    DriverFaulted = 3,
    DriverAutoDisabled = 4,
    DriverFlushed = 5,
    RingSaturated = 6,
}
