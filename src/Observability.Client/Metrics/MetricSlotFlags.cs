namespace Observability.Client.Metrics;

[Flags]
public enum MetricSlotFlags : byte
{
    Inactive = 0,
    Active = 1 << 0,
    Draining = 1 << 1,
    Disabled = 1 << 2,
}
