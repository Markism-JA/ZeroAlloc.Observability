using Observability.Core.Control;
using Observability.Core.Egress;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Config;

public sealed class InitSettings : CommandSettings
{
    [CommandOption("-s|--scope <scope>")]
    public string Scope { get; init; } = UdsEndpointResolver.DefaultAppScope;

    [CommandOption("-p|--prefix <prefix>")]
    public string Prefix { get; init; } = MemDefaults.DefaultSegmentPrefix;

    [CommandOption("--schema <path>")]
    public string SchemaPath { get; init; } = "manifests/telemetry-schema.json";

    [CommandOption("-f|--force")]
    public bool Force { get; init; }
}
