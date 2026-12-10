using System.ComponentModel;
using Observability.Cli.Commands.Common;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Nodes;

public sealed class NodesShowSettings : ObservabilitySettings
{
    [CommandArgument(0, "[nodeId]")]
    [Description(
        "The logical Node ID to inspect. If omitted, defaults to 'defaultNodeId' in obs.config.json."
    )]
    public ushort? NodeId { get; init; }

    [CommandOption("-h|--highway <highwayId>")]
    [Description("Filter inspection strictly to a specific execution lane / Highway ID (0-255).")]
    public byte? HighwayId { get; init; }

    [CommandOption("-e|--egress-only")]
    [Description(
        "Inspect only the Egress aggregation fabric (rings, sweepers, drivers, shm partitions)."
    )]
    [DefaultValue(false)]
    public bool EgressOnly { get; init; }

    [CommandOption("-s|--senders-only")]
    [Description("Inspect only the workload senders and highways emitting into this node.")]
    [DefaultValue(false)]
    public bool SendersOnly { get; init; }

    [CommandOption("-r|--raw")]
    [Description("Display raw unmanaged superblock memory offsets and alignment bytes.")]
    [DefaultValue(false)]
    public bool Raw { get; init; }

    [CommandOption("-j|--json")]
    [Description("Format output as a machine-readable JSON object.")]
    [DefaultValue(false)]
    public bool Json { get; init; }

    public override ValidationResult Validate()
    {
        if (NodeId.HasValue && NodeId.Value == 0xFFFF)
        {
            return ValidationResult.Error(
                "Node ID 0xFFFF is reserved for broadcast routing and cannot be inspected."
            );
        }

        if (EgressOnly && SendersOnly)
        {
            return ValidationResult.Error("Cannot specify both --egress-only and --senders-only.");
        }

        return ValidationResult.Success();
    }
}
