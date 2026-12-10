namespace Observability.Core.Metrics;

/// <summary>
/// Implemented automatically by the Source Generator for any struct marked with [TelemetryMetric].
/// </summary>
public interface ITelemetryMetric
{
    public static abstract uint MetricTypeId { get; }
    public static abstract string TableName { get; }
    public static abstract byte PayloadSize { get; }
}
