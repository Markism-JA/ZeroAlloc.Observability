using System.Text.Json.Serialization;

namespace Observability.TelemetryManifest.Schema.Models;

public sealed class EnumMemberDefinition
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("value")]
    public long Value { get; init; }
}
