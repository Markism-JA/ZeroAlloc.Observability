using System.Text.Json.Serialization;

namespace Observability.TelemetryManifest.Schema.Models;

public sealed class SchemaManifest
{
    [JsonPropertyName("version")]
    public string Version { get; init; } = "1.0.0";

    [JsonPropertyName("events")]
    public List<EventDefinition> Events { get; init; } = [];

    [JsonPropertyName("metrics")]
    public List<MetricDefinition> Metrics { get; init; } = [];
}
