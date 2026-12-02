namespace Observability.Cli.Commands.Top;

public readonly record struct SenderKey(ushort NodeId, byte HighwayId)
{
    public override string ToString() => $"N{NodeId:D2}:H{HighwayId:D2}";
}
