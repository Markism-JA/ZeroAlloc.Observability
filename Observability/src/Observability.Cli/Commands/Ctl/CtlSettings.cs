using System.ComponentModel;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Ctl;

public sealed class CtlStatusSettings : CtlBaseSettings
{
    [CommandArgument(0, "[nodeId]")]
    [Description("Target logical Node ID (default: 0).")]
    public ushort? NodeId { get; init; }
}

public sealed class CtlSetLevelSettings : CtlBaseSettings
{
    [CommandArgument(0, "<nodeId>")]
    [Description("Target logical Node ID.")]
    public ushort NodeId { get; init; }

    [CommandArgument(1, "<level>")]
    [Description("Diagnostic severity level (Off, Critical, Error, Warn, Info, Debug, Trace or 0-6).")]
    public string Level { get; init; } = string.Empty;
}

public sealed class CtlSetHighwaySettings : CtlBaseSettings
{
    [CommandArgument(0, "<nodeId>")]
    [Description("Target logical Node ID.")]
    public ushort NodeId { get; init; }

    [CommandArgument(1, "<highwayId>")]
    [Description("Target execution highway/ring ID.")]
    public byte HighwayId { get; init; }

    [CommandArgument(2, "<level>")]
    [Description("Diagnostic severity level (Off, Critical, Error, Warn, Info, Debug, Trace or 0-6).")]
    public string Level { get; init; } = string.Empty;
}

public sealed class CtlClearSettings : CtlBaseSettings
{
    [CommandArgument(0, "<nodeId>")]
    [Description("Target logical Node ID.")]
    public ushort NodeId { get; init; }

    [CommandOption("-w|--highway <id>")]
    [Description("Target specific highway ID to clear (default: 0 clears all).")]
    public byte HighwayId { get; init; } = 0;
}
