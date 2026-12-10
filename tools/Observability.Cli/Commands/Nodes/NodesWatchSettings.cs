using System.ComponentModel;
using Observability.Cli.Commands.Common;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Nodes;

public sealed class NodesWatchSettings : ObservabilitySettings
{
    [CommandOption("--interval <ms>")]
    [Description("Polling sweep interval in milliseconds.")]
    [DefaultValue(250)]
    public int IntervalMs { get; init; } = 250;

    [CommandOption("-a|--all")]
    [Description("Show dead and unlinked nodes in addition to active nodes.")]
    [DefaultValue(false)]
    public bool ShowAll { get; init; }

    [CommandOption("-j|--json")]
    [Description("Stream state transitions as JSON lines.")]
    [DefaultValue(false)]
    public bool Json { get; init; }

    public override bool IsJsonOutput => Json;
}
