using System.ComponentModel;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Observability.Tools.SchemaExporter;

public sealed class ExportCommandSettings : CommandSettings
{
    [Description("One or more .csproj or .dll target paths to evaluate.")]
    [CommandArgument(0, "[TARGETS]")]
    public string[]? Targets { get; init; }

    [Description("Target project file path (.csproj). Can be specified multiple times.")]
    [CommandOption("-p|--project <PATH>")]
    public string[]? Projects { get; init; }

    [Description("Target assembly path (.dll). Can be specified multiple times.")]
    [CommandOption("-a|--assembly <PATH>")]
    public string[]? Assemblies { get; init; }

    [Description("Build configuration used when evaluating .csproj targets (Debug or Release).")]
    [CommandOption("-c|--configuration <CONFIG>")]
    [DefaultValue("Debug")]
    public string Configuration { get; init; } = "Debug";

    [Description(
        "Automatically trigger 'dotnet build' if target assembly is missing or when evaluating .csproj."
    )]
    [CommandOption("-b|--build")]
    [DefaultValue(false)]
    public bool AutoBuild { get; init; }

    // --- Output File Paths ---

    [Description("Destination file path for the telemetry schema (events & metrics).")]
    [CommandOption("-t|-o|--telemetry-output|--output <PATH>")]
    [DefaultValue("./telemetry-schema.json")]
    public string TelemetryOutputPath { get; init; } = "./telemetry-schema.json";

    [Description(
        "Destination file path for the egress driver manifest (drivers, slots, error codes)."
    )]
    [CommandOption("-d|--driver-output <PATH>")]
    [DefaultValue("./egress-manifest.json")]
    public string DriverOutputPath { get; init; } = "./egress-manifest.json";

    [Description("Optional destination path to export ClickHouse DDL migration SQL.")]
    [CommandOption("-s|--sql-output <PATH>")]
    public string? SqlOutputPath { get; init; }

    [Description(
        "Optional destination path for a consolidated unified schema containing events, metrics, AND drivers."
    )]
    [CommandOption("-u|--unified-output <PATH>")]
    public string? UnifiedOutputPath { get; init; }

    // --- Execution Flags ---

    [Description(
        "Verifies if disk schemas match target assemblies without modifying disk. Returns exit code 4 on drift."
    )]
    [CommandOption("-v|--verify-only")]
    [DefaultValue(false)]
    public bool VerifyOnly { get; init; }

    [Description("Minifies the exported JSON to strip whitespace.")]
    [CommandOption("--minify")]
    [DefaultValue(false)]
    public bool Minify { get; init; }

    [Description("Suppresses console rendering except for fatal errors.")]
    [CommandOption("-q|--silent")]
    [DefaultValue(false)]
    public bool Silent { get; init; }

    public override ValidationResult Validate()
    {
        var allTargets = GetAllRawTargets();
        if (allTargets.Count == 0)
        {
            return ValidationResult.Error(
                "At least one target (.csproj or .dll) must be specified via argument or --project/--assembly."
            );
        }

        return ValidationResult.Success();
    }

    public List<string> GetAllRawTargets()
    {
        var list = new List<string>();
        if (Targets != null)
            list.AddRange(Targets);
        if (Projects != null)
            list.AddRange(Projects);
        if (Assemblies != null)
            list.AddRange(Assemblies);
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
