using System.ComponentModel;
using Observability.Cli.Commands.Common;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Drivers;

public sealed class DriversListSettings : ObservabilitySettings
{
    [CommandOption("-n|--node <nodeId>")]
    [Description("Target logical Node ID (default: all discovered nodes).")]
    public ushort? NodeId { get; init; }

    [CommandOption("--only-traffic")]
    [Description("Filter for drivers that have processed items or batches.")]
    [DefaultValue(false)]
    public bool OnlyWithTraffic { get; init; }

    [CommandOption("-j|--json")]
    [Description("Format output as a machine-readable JSON array.")]
    [DefaultValue(false)]
    public bool Json { get; init; }

    public override bool IsJsonOutput => Json;
}

public sealed class DriversShowSettings : ObservabilitySettings
{
    [CommandArgument(0, "<nodeId>")]
    [Description("Target logical Node ID.")]
    public ushort NodeId { get; init; }

    [CommandArgument(1, "<driverId>")]
    [Description("Target driver registry slot index (0..63).")]
    public ushort DriverId { get; init; }

    [CommandOption("-j|--json")]
    [Description("Format output as a machine-readable JSON object.")]
    [DefaultValue(false)]
    public bool Json { get; init; }

    public override bool IsJsonOutput => Json;
}

public sealed class DriversSweepSettings : ObservabilitySettings
{
    [CommandOption("-n|--node <nodeId>")]
    [Description("Target logical Node ID (default: all nodes).")]
    public ushort? NodeId { get; init; }

    [CommandOption("-w|--watch")]
    [Description("Continuously sweep driver metrics in a live terminal view.")]
    [DefaultValue(false)]
    public bool Watch { get; init; }

    [CommandOption("-m|--mutated")]
    [Description("Filter for slots mutated since the last sweep pass.")]
    [DefaultValue(false)]
    public bool MutatedOnly { get; init; }

    [CommandOption("--interval <ms>")]
    [Description("Sweep polling refresh interval in milliseconds.")]
    [DefaultValue(500)]
    public int IntervalMs { get; init; } = 500;

    [CommandOption("-j|--json")]
    [Description("Format output as JSON stream.")]
    [DefaultValue(false)]
    public bool Json { get; init; }

    public override bool IsJsonOutput => Json;
}
