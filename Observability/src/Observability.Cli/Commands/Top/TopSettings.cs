using System.ComponentModel;
using Observability.Cli.Commands.Common;
using Observability.Core;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Top;

public sealed class TopSettings : ObservabilitySettings
{
    [CommandOption("-n|--node <nodeId>")]
    [Description("Lock cockpit focus to a single logical Node ID.")]
    public ushort? NodeId { get; init; }

    [CommandOption("-l|--min-level <level>")]
    [Description("Minimum event severity to display in the rolling log pane.")]
    [DefaultValue(DiagnosticLevel.Info)]
    public DiagnosticLevel MinLevel { get; init; } = DiagnosticLevel.Info;

    [CommandOption("--interval <ms>")]
    [Description("Dashboard refresh rate in milliseconds.")]
    [DefaultValue(250)]
    public int IntervalMs { get; init; } = 250;

    [CommandOption("--mock")]
    [Description("Launch cockpit in simulated mock mode with synthetic cluster telemetry.")]
    [DefaultValue(false)]
    public bool Mock { get; init; }

    [CommandOption("--history-path <path>")]
    [Description("Custom file path to store/reload persistent session telemetry history.")]
    public string? HistoryPath { get; init; }

    [CommandOption("--no-history")]
    [Description("Disable loading or saving persistent event history to disk across runs.")]
    [DefaultValue(false)]
    public bool NoHistory { get; init; }
}
