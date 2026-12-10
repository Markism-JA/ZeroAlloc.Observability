namespace Observability.Client;

public enum DiagnosticLevel : byte
{
    Off = 0,
    Critical = 1,
    Error = 2,
    Warning = 3,
    Info = 4,
    Debug = 5,
    Trace = 6,
}
