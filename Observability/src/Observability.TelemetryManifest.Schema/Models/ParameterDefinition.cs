using System.Text.Json.Serialization;

namespace Observability.TelemetryManifest.Schema.Models;

public sealed class ParameterDefinition
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("columnName")]
    public string? ColumnName { get; init; }

    [JsonPropertyName("argIndex")]
    public byte ArgIndex { get; init; }

    [JsonPropertyName("bitOffset")]
    public byte BitOffset { get; init; }

    [JsonPropertyName("bitWidth")]
    public byte BitWidth { get; init; }

    [JsonPropertyName("bitMaskHex")]
    public string? BitMaskHex { get; init; }

    [JsonPropertyName("typeName")]
    public string TypeName { get; init; } = string.Empty;

    [JsonPropertyName("isEnum")]
    public bool IsEnum { get; init; }

    [JsonPropertyName("isFlags")]
    public bool IsFlags { get; init; }

    [JsonPropertyName("enumMembers")]
    public List<EnumMemberDefinition> EnumMembers { get; init; } = [];
}
