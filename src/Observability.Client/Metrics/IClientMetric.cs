namespace Observability.Client.Metrics;

/// <summary>
/// Marker interface for unmanaged client metric value types (must be struct, unmanaged, &lt;= 64 bytes).
/// </summary>
public interface IClientMetric { }
