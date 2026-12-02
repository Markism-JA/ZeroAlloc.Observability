namespace Observability.Runtime.Probe.Hosting;

/// <summary>
/// Declaration specifying a named, pinned SPSC telemetry highway lane.
/// </summary>
public sealed record ProbeHighwayDeclaration(
    string Name,
    byte? HighwayId = null,
    string? Description = null
);
