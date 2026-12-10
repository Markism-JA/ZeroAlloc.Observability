using System.ComponentModel;
using Observability.Cli.Commands.Common;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Doctor;

public sealed class DoctorSettings : ObservabilitySettings
{
    [CommandOption("-v|--verbose")]
    [Description("Show detailed passing checks and individual partition offsets.")]
    public bool Verbose { get; init; }

    [CommandOption("-j|--json")]
    [Description("Format diagnostic report as machine-readable JSON for CI/CD checks.")]
    public bool Json { get; init; }

    public override bool IsJsonOutput => Json;
}
