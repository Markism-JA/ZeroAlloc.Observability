using Observability.Reader.Engine;

namespace Observability.Cli.Commands.Top;

public sealed class MetricSlotState
{
    public MetricRecord Record { get; set; }
    public long LastAdvancementTicks { get; set; }
    public long LastSeenTimestampNs { get; set; }
}
