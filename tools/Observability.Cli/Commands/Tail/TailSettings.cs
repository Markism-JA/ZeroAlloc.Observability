using System.ComponentModel;
using Observability.Cli.Commands.Common;
using Observability.Core;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Tail;

public sealed class TailSettings : ObservabilitySettings
{
    [CommandOption("-n|--node <nodeId>")]
    [Description("Target logical Node ID (default: 0xFFFF wildcard).")]
    public ushort? NodeId { get; init; }

    [CommandOption("-w|--highway <highwayId>")]
    [Description("Target execution highway/ring ID (default: 0xFF wildcard).")]
    public byte? HighwayId { get; init; }

    [CommandOption("-l|--level <level>")]
    [Description("Minimum diagnostic severity level (Trace, Debug, Info, Warn, Error, Critical).")]
    [DefaultValue(DiagnosticLevel.Trace)]
    public DiagnosticLevel MinLevel { get; init; } = DiagnosticLevel.Trace;

    [CommandOption("--max-level <level>")]
    [Description("Maximum diagnostic severity level.")]
    [DefaultValue(DiagnosticLevel.Critical)]
    public DiagnosticLevel MaxLevel { get; init; } = DiagnosticLevel.Critical;

    [CommandOption("-e|--event <name>")]
    [Description("Filter by event method name (e.g. PeerConnected, CombatHit).")]
    public string? EventName { get; init; }

    [CommandOption("-t|--template <templateId>")]
    [Description("Filter by specific numeric template ID.")]
    public uint? TemplateId { get; init; }

    [CommandOption("-c|--count <number>")]
    [Description("Stop tailing after receiving N matching events.")]
    public int? Count { get; init; }

    [CommandOption("-g|--grep <pattern>")]
    [Description("Semantic argument pattern to search for.")]
    public string? Grep { get; init; }

    [CommandOption("-i|--ignore-case")]
    [Description("Perform case-insensitive semantic grep.")]
    [DefaultValue(false)]
    public bool IgnoreCase { get; init; }

    [CommandOption("-v|--invert-match")]
    [Description("Invert filter matching criteria.")]
    [DefaultValue(false)]
    public bool InvertMatch { get; init; }

    [CommandOption("--arg0-mask <hex>")]
    [Description("In-register 64-bit mask against Arg0 (hex).")]
    public string? Arg0Mask { get; init; }

    [CommandOption("--arg0-expected <hex>")]
    [Description("Required 64-bit expected value for (Arg0 & mask).")]
    public string? Arg0Expected { get; init; }

    [CommandOption("--arg1-mask <hex>")]
    [Description("In-register 64-bit mask against Arg1 (hex).")]
    public string? Arg1Mask { get; init; }

    [CommandOption("--arg1-expected <hex>")]
    [Description("Required 64-bit expected value for (Arg1 & mask).")]
    public string? Arg1Expected { get; init; }

    [CommandOption("-o|--output <format>")]
    [Description("Output format: 'text', 'json', or 'compact'.")]
    [DefaultValue("text")]
    public string Output { get; init; } = "text";

    [CommandOption("--poll-interval <ms>")]
    [Description("Backoff delay in milliseconds when no frames are pending.")]
    [DefaultValue(5)]
    public int PollIntervalMs { get; init; } = 5;

    [CommandOption("--no-color")]
    [Description("Disable ANSI color escape codes.")]
    [DefaultValue(false)]
    public bool NoColor { get; init; }

    public override bool IsJsonOutput => Output.Equals("json", StringComparison.OrdinalIgnoreCase);
}
