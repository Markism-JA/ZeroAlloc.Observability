using System.Text.Json.Serialization;

namespace Observability.TelemetryManifest.Schema.Models;

public sealed class MetricDefinition
{
    [JsonPropertyName("metricTypeId")]
    public uint MetricTypeId { get; init; }

    [JsonPropertyName("metricTypeIdHex")]
    public string? MetricTypeIdHex { get; init; }

    [JsonPropertyName("structName")]
    public string? StructName { get; init; }

    [JsonPropertyName("namespace")]
    public string? Namespace { get; init; }

    [JsonPropertyName("tableName")]
    public string? TableName { get; init; }

    [JsonPropertyName("payloadSize")]
    public byte PayloadSize { get; init; }

    [JsonPropertyName("fields")]
    public List<MetricFieldDefinition> Fields { get; init; } = [];
}
