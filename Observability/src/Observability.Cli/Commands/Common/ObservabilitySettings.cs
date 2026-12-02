using System.ComponentModel;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Common;

public abstract class ObservabilitySettings : CommandSettings
{
    [CommandOption("--config <path>")]
    [Description("Explicit path to obs.config.json configuration file.")]
    public string? ConfigPath { get; init; }

    [CommandOption("--schema <path>")]
    [Description("Explicit path to telemetry-schema.json manifest.")]
    public string? SchemaPath { get; init; }

    /// <summary>
    /// Overridden by commands supporting JSON output to suppress banner diagnostics.
    /// </summary>
    public virtual bool IsJsonOutput => false;
}
