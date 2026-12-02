using System.Text.Json.Serialization;

namespace Observability.TelemetryManifest.Schema.Models;

public sealed class EventDefinition
{
    [JsonPropertyName("templateId")]
    public uint TemplateId { get; init; }

    [JsonPropertyName("templateIdHex")]
    public string? TemplateIdHex { get; init; }

    [JsonPropertyName("groupName")]
    public string? GroupName { get; init; }

    [JsonPropertyName("groupId")]
    public uint GroupId { get; init; }

    [JsonPropertyName("containingClass")]
    public string? ContainingClass { get; init; }

    [JsonPropertyName("methodName")]
    public string? MethodName { get; init; }

    [JsonPropertyName("level")]
    public byte Level { get; init; }

    [JsonPropertyName("levelName")]
    public string? LevelName { get; init; }

    [JsonPropertyName("format")]
    public string? Format { get; init; }

    [JsonPropertyName("parameters")]
    public List<ParameterDefinition> Parameters { get; init; } = [];
}
