using System.ComponentModel;
using Observability.Cli.Commands.Common;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Nodes;

public sealed class NodesListSettings : ObservabilitySettings
{
    [CommandOption("-a|--all")]
    [Description("Display all slots including detached and dead nodes.")]
    [DefaultValue(false)]
    public bool ShowAll { get; init; }

    [CommandOption("-j|--json")]
    [Description("Format output as a machine-readable JSON array.")]
    [DefaultValue(false)]
    public bool Json { get; init; }
}
