using Microsoft.CodeAnalysis.Diagnostics;

namespace Observability.Generators.Models;

public readonly record struct GeneratorOptions(
    bool EmitProbeExtensions,
    bool EmitMetricDeclarations,
    bool EmitTelemetryManifest,
    bool EmitClickHouseDdl,
    bool EmitClickHouseDriverWiring,
    bool EmitEgressManifest
)
{
    public static GeneratorOptions FromAnalyzerConfig(AnalyzerConfigOptions options)
    {
        return new GeneratorOptions(
            EmitProbeExtensions: ReadBool(
                options,
                "build_property.ObservabilityEmitProbeExtensions",
                defaultValue: true
            ),
            EmitMetricDeclarations: ReadBool(
                options,
                "build_property.ObservabilityEmitMetricDeclarations",
                defaultValue: true
            ),
            EmitTelemetryManifest: ReadBool(
                options,
                "build_property.ObservabilityEmitTelemetryManifest",
                defaultValue: false
            ),
            EmitClickHouseDdl: ReadBool(
                options,
                "build_property.ObservabilityEmitClickHouseDdl",
                defaultValue: false
            ),
            EmitClickHouseDriverWiring: ReadBool(
                options,
                "build_property.ObservabilityEmitClickHouseDriverWiring",
                defaultValue: false
            ),
            EmitEgressManifest: ReadBool(
                options,
                "build_property.ObservabilityEmitEgressManifest",
                defaultValue: false
            )
        );
    }

    private static bool ReadBool(AnalyzerConfigOptions options, string key, bool defaultValue)
    {
        return options.TryGetValue(key, out string? value) && bool.TryParse(value, out bool result)
            ? result
            : defaultValue;
    }
}
