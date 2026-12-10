namespace Observability.Cli.Configuration;

public sealed record ObsConfig
{
    public string AppScope { get; init; } = "obs";
    public string SegmentPrefix { get; init; } = "obs";
    public string? SchemaPath { get; init; }
    public string? EgressManifestPath { get; init; }
    public ushort? DefaultNodeId { get; init; }
    public byte? DefaultHighwayId { get; init; }
    public string? HistoryPath { get; init; }
    public bool PersistHistory { get; init; } = true;

    public string? ResolvedSchemaPath { get; internal set; }
    public string? ResolvedEgressManifestPath { get; internal set; }
    public string? ConfigFilePath { get; internal set; }
}
