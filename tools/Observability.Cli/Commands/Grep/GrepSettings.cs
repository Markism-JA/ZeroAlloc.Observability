using System.ComponentModel;
using Observability.Cli.Commands.Common;
using Observability.Core;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Grep;

public sealed class GrepSettings : ObservabilitySettings
{
    [CommandArgument(0, "[pattern]")]
    [Description("Semantic argument pattern, event name, or regex to search for.")]
    public string? Pattern { get; init; }

    [CommandOption("-g|--grep <pattern>")]
    [Description("Alias for search pattern.")]
    public string? GrepPattern { get; init; }

    [CommandOption("-I|--interactive")]
    [Description("Launch interactive fzf-style fuzzy finder with schema autocompletions.")]
    [DefaultValue(false)]
    public bool Interactive { get; init; }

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
    [Description("Filter by event method name (e.g., PeerConnected, CombatHit).")]
    public string? EventName { get; init; }

    [CommandOption("-t|--template <templateId>")]
    [Description("Filter by specific numeric template ID.")]
    public uint? TemplateId { get; init; }

    [CommandOption("-i|--ignore-case")]
    [Description("Perform case-insensitive semantic grep.")]
    [DefaultValue(false)]
    public bool IgnoreCase { get; init; }

    [CommandOption("-v|--invert-match")]
    [Description("Invert filter matching criteria.")]
    [DefaultValue(false)]
    public bool InvertMatch { get; init; }

    [CommandOption("-m|--max-count|-c|--limit <number>")]
    [Description("Maximum number of matching events to scan/output (default: 100).")]
    [DefaultValue(100)]
    public int MaxCount { get; init; } = 100;

    [CommandOption("--since <duration>")]
    [Description("Relative start window (e.g., 30s, 5m, 2h).")]
    public string? Since { get; init; }

    [CommandOption("--until <duration>")]
    [Description("Relative end cutoff (e.g., 10s).")]
    public string? Until { get; init; }

    [CommandOption("--from-epoch <ns>")]
    [Description("Explicit start timestamp in nanoseconds since Unix epoch.")]
    public long? FromEpochNs { get; init; }

    [CommandOption("--to-epoch <ns>")]
    [Description("Explicit end timestamp in nanoseconds since Unix epoch.")]
    public long? ToEpochNs { get; init; }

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

    [CommandOption("-r|--reverse")]
    [Description("Print matches in reverse chronological order (newest first).")]
    [DefaultValue(false)]
    public bool Reverse { get; init; }

    [CommandOption("-o|--output <format>")]
    [Description("Output format: 'text', 'json', or 'compact'.")]
    [DefaultValue("text")]
    public string Output { get; init; } = "text";

    [CommandOption("--no-color")]
    [Description("Disable ANSI color escape codes.")]
    [DefaultValue(false)]
    public bool NoColor { get; init; }

    public string? ResolvedPattern => !string.IsNullOrEmpty(Pattern) ? Pattern : GrepPattern;

    public override bool IsJsonOutput => Output.Equals("json", StringComparison.OrdinalIgnoreCase);
}
