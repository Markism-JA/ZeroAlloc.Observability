using System.ComponentModel;
using Observability.Cli.Commands.Common;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Metrics;

public sealed class MetricsShowSettings : ObservabilitySettings
{
    [CommandArgument(0, "<METRIC>")]
    [Description(
        "Metric Struct Name (e.g., WorldSimulationMetric) or Type ID (e.g., 1 or 0x0001)."
    )]
    public string MetricNameOrId { get; init; } = string.Empty;

    [CommandOption("-n|--node <nodeId>")]
    [Description("Filter inspection to a specific Host Egress or Origin Sender Node ID.")]
    public ushort? NodeId { get; init; }

    [CommandOption("-H|--highway <highwayId>")]
    [Description("Filter inspection to a specific Highway execution lane (0-255).")]
    public byte? HighwayId { get; init; }

    [CommandOption("-r|--raw")]
    [Description("Display raw unmanaged 64-byte payload memory hex alongside decoded fields.")]
    [DefaultValue(false)]
    public bool Raw { get; init; }

    [CommandOption("-w|--watch")]
    [Description("Continuously poll and refresh metric snapshot in real time.")]
    [DefaultValue(false)]
    public bool Watch { get; init; }

    [CommandOption("--interval <ms>")]
    [Description("Polling refresh interval in milliseconds.")]
    [DefaultValue(500)]
    public int IntervalMs { get; init; } = 500;

    [CommandOption("-j|--json")]
    [Description("Format output as a machine-readable JSON object.")]
    [DefaultValue(false)]
    public bool Json { get; init; }

    public override ValidationResult Validate()
    {
        if (string.IsNullOrWhiteSpace(MetricNameOrId))
        {
            return ValidationResult.Error("Metric name or Type ID must be specified.");
        }

        if (IntervalMs < 10)
        {
            return ValidationResult.Error("Interval cannot be less than 10ms.");
        }

        return ValidationResult.Success();
    }
}
