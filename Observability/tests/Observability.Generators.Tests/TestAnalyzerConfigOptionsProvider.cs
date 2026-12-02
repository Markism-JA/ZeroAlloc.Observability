using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Observability.Generators.Tests;

internal sealed class TestAnalyzerConfigOptionsProvider : AnalyzerConfigOptionsProvider
{
    private readonly AnalyzerConfigOptions _options;

    public TestAnalyzerConfigOptionsProvider(IDictionary<string, string>? options = null)
    {
        // Default test harness configuration enables all generator pipelines
        var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["build_property.ObservabilityEmitProbeExtensions"] = "true",
            ["build_property.ObservabilityEmitMetricDeclarations"] = "true",
            ["build_property.ObservabilityEmitClickHouseDdl"] = "true",
            ["build_property.ObservabilityEmitClickHouseDriverWiring"] = "true",
            ["build_property.ObservabilityEmitTelemetryManifest"] = "true",
            ["build_property.ObservabilityEmitEgressManifest"] = "true",
        };

        // Merge custom test overrides on top of defaults
        if (options != null)
        {
            foreach (var (key, value) in options)
            {
                merged[key] = value;
            }
        }

        _options = new DictionaryAnalyzerConfigOptions(merged);
    }

    public override AnalyzerConfigOptions GlobalOptions => _options;

    public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => _options;

    public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => _options;

    private sealed class DictionaryAnalyzerConfigOptions(IDictionary<string, string> dict)
        : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, out string? value) =>
            dict.TryGetValue(key, out value);
    }
}
