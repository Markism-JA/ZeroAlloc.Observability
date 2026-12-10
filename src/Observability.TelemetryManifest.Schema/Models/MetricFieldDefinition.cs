using System.Text.Json.Serialization;

namespace Observability.TelemetryManifest.Schema.Models;

public sealed class MetricFieldDefinition
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("typeName")]
    public string TypeName { get; init; } = string.Empty;

    [JsonPropertyName("byteOffset")]
    public int ByteOffset { get; init; }

    [JsonPropertyName("byteSize")]
    public int ByteSize { get; init; }

    [JsonPropertyName("clickHouseType")]
    public string? ClickHouseType { get; init; }
}
