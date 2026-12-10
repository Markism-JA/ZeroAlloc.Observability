namespace Observability.Probe.Primitives.Metric;

[Flags]
public enum MetricSlotFlags : byte
{
    Inactive = 0,
    Active = 1 << 0,
    Draining = 1 << 1,
}
