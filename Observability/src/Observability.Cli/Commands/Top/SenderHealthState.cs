namespace Observability.Cli.Commands.Top;

public enum SenderHealthState : byte
{
    Active = 0,
    Stale = 1,
    Dead = 2,
    Disconnected = 3,
}
