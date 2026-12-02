using System.ComponentModel;
using Observability.Cli.Commands.Common;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Metrics;

public sealed class MetricsSweepSettings : ObservabilitySettings
{
    [CommandOption("-n|--node <nodeId>")]
    [Description("Filter sweep to target origin Sender Node ID.")]
    public ushort? NodeId { get; init; }

    [CommandOption("-H|--highway <highwayId>")]
    [Description("Filter sweep to target Highway execution lane (0-255).")]
    public byte? HighwayId { get; init; }

    [CommandOption("-t|--type <typeId>")]
    [Description("Filter sweep to a specific Metric Type ID (e.g., 1 or 0x0001).")]
    public ushort? MetricTypeId { get; init; }

    [CommandOption("-m|--mutated")]
    [Description("Only capture metric slots that mutated since the previous sweep pass.")]
    public bool MutatedOnly { get; init; }

    [CommandOption("-w|--watch")]
    [Description("Continuously sweep and refresh in an interactive terminal dashboard.")]
    public bool Watch { get; init; }

    [CommandOption("--interval <ms>")]
    [Description("Polling sweep interval in milliseconds.")]
    [DefaultValue(500)]
    public int IntervalMs { get; init; } = 500;

    [CommandOption("-j|--json")]
    [Description("Format output as newline-delimited JSON objects.")]
    public bool Json { get; init; }

    public override ValidationResult Validate()
    {
        if (IntervalMs < 10)
        {
            return ValidationResult.Error("Interval cannot be less than 10ms.");
        }

        return ValidationResult.Success();
    }
}
