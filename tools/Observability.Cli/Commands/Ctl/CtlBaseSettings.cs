using System.ComponentModel;
using Observability.Cli.Commands.Common;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Ctl;

public abstract class CtlBaseSettings : ObservabilitySettings
{
    [CommandOption("-s|--scope <name>")]
    [Description("Application scope name (default: obs).")]
    public string Scope { get; init; } = "obs";

    [CommandOption("--socket <path>")]
    [Description("Explicit path override to Unix domain socket.")]
    public string? SocketPath { get; init; }

    [CommandOption("--timeout <ms>")]
    [Description("Socket RPC response timeout in milliseconds.")]
    [DefaultValue(1000)]
    public int TimeoutMs { get; init; } = 1000;

    [CommandOption("-j|--json")]
    [Description("Output response as machine-readable JSON.")]
    [DefaultValue(false)]
    public bool Json { get; init; }

    public override bool IsJsonOutput => Json;
}
