namespace Observability.Core.Attributes;

[AttributeUsage(AttributeTargets.Struct)]
public sealed class TelemetryMetricAttribute : Attribute
{
    /// <summary>
    /// 32-bit metric type identifier.
    /// If 0, the Source Generator automatically derives a deterministic 32-bit hash
    /// from <see cref="TableName"/> or the struct's fully qualified name.
    /// </summary>
    public uint MetricTypeId { get; set; }

    /// <summary>
    /// Explicit override identifier used to resolve cross-assembly hash collisions
    /// detected by the Schema Exporter without requiring table renames.
    /// </summary>
    public uint OverrideId { get; set; }

    /// <summary>
    /// Target ClickHouse table name or schema entity name.
    /// </summary>
    public string TableName { get; set; }

    /// <summary>
    /// Auto-hashed constructor: MetricTypeId is derived automatically by the Source Generator.
    /// </summary>
    public TelemetryMetricAttribute(string tableName)
    {
        TableName = tableName;
        MetricTypeId = 0;
    }

    /// <summary>
    /// Explicit metric type ID constructor widened to uint.
    /// Used when dense slot indexing (e.g., slot 10 in a pre-allocated LatestMetricStore slab) is required.
    /// </summary>
    public TelemetryMetricAttribute(uint metricTypeId, string tableName)
    {
        MetricTypeId = metricTypeId;
        TableName = tableName;
    }
}
