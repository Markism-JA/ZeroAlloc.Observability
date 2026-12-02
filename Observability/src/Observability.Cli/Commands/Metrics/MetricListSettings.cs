using System.ComponentModel;
using Observability.Cli.Commands.Common;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Metrics;

public sealed class MetricsListSettings : ObservabilitySettings
{
    [CommandArgument(0, "[filter]")]
    [Description(
        "Optional pattern to filter metric struct names or ClickHouse destination tables."
    )]
    public string? Filter { get; init; }

    [CommandOption("-w|--wide")]
    [Description("Display extended field schema signatures and types inline.")]
    [DefaultValue(false)]
    public bool Wide { get; init; }

    [CommandOption("-j|--json")]
    [Description("Format output as a machine-readable JSON array.")]
    [DefaultValue(false)]
    public bool Json { get; init; }

    public override bool IsJsonOutput => Json;
}
