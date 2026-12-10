using Observability.Cli.Configuration;
using Observability.Cli.Formatting;
using Observability.Reader.Client;
using Observability.Reader.Discovery;
using Observability.TelemetryManifest.Schema.Models;
using Observability.TelemetryManifest.Schema.Repository;

namespace Observability.Cli.Commands.Common;

public sealed class ObservabilityContext : IDisposable
{
    public ObsConfig Config { get; }
    public SchemaRepository? Schema { get; }
    public DriverManifestRepository Drivers { get; }
    public ClusterReaderSession Session { get; }
    public bool IsInteractive { get; }
    public bool IsMockMode { get; set; }

    /// <summary>
    /// Indicates whether a valid telemetry schema repository was loaded into this context.
    /// </summary>
    public bool HasSchema => Schema != null;

    public ObservabilityContext(
        ObsConfig config,
        SchemaRepository? schema,
        DriverManifestRepository drivers,
        ClusterReaderSession? session,
        bool isInteractive,
        bool isMockMode = false
    )
    {
        Config = config;
        Schema = schema;
        Drivers = drivers;
        Session = session!;
        IsInteractive = isInteractive;
        IsMockMode = isMockMode;

        // Set global schema for the unmanaged formatter pointer
        DefaultEventFormatter.ActiveSchema = schema;
    }

    public static ObservabilityContext Create(ObservabilitySettings settings)
    {
        var config = ProjectConfigResolver.Resolve(settings.ConfigPath, settings.SchemaPath);
        bool isInteractive = !Console.IsOutputRedirected && !settings.IsJsonOutput;

        // 1. Hydrate telemetry schema if present
        SchemaRepository? schema = null;
        if (!string.IsNullOrEmpty(config.ResolvedSchemaPath))
        {
            try
            {
                schema = SchemaRepository.Load(config.ResolvedSchemaPath);
                if (isInteractive)
                {
                    Console.Error.WriteLine(
                        $"\u001b[90mLoaded schema: {Path.GetFileName(config.ResolvedSchemaPath)} ({schema.EventsCount} events, {schema.MetricsCount} metrics)\u001b[0m"
                    );
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(
                    $"\u001b[33mWarning: Failed to parse schema '{config.ResolvedSchemaPath}': {ex.Message}\u001b[0m"
                );
            }
        }
        else if (isInteractive)
        {
            Console.Error.WriteLine(
                "\u001b[90mNotice: No telemetry schema loaded. Using raw register hex.\u001b[0m"
            );
        }

        // 1b. Hydrate driver manifest if present
        DriverManifestRepository drivers = DriverManifestRepository.Empty;
        if (!string.IsNullOrEmpty(config.ResolvedEgressManifestPath))
        {
            try
            {
                drivers = DriverManifestRepository.Load(config.ResolvedEgressManifestPath);
            }
            catch (Exception ex)
            {
                if (isInteractive)
                {
                    Console.Error.WriteLine(
                        $"\u001b[33mWarning: Failed to parse egress manifest '{config.ResolvedEgressManifestPath}': {ex.Message}\u001b[0m"
                    );
                }
            }
        }

        // 2. Configure discovery boundaries
        var discoveryOptions = ClusterDiscoveryOptions.Default with
        {
            SegmentPrefix = config.SegmentPrefix,
        };

        var session = new ClusterReaderSession(in discoveryOptions);
        return new ObservabilityContext(config, schema, drivers, session, isInteractive);
    }

    /// <summary>
    /// Safely returns all loaded event schema definitions, or an empty collection if no schema is present.
    /// </summary>
    public IReadOnlyCollection<EventDefinition> GetAllEvents() =>
        Schema?.GetAllEvents() ?? Array.Empty<EventDefinition>();

    /// <summary>
    /// Safely returns all loaded metric schema definitions, or an empty collection if no schema is present.
    /// </summary>
    public IReadOnlyCollection<MetricDefinition> GetAllMetrics() =>
        Schema?.GetAllMetrics() ?? Array.Empty<MetricDefinition>();

    public void Dispose()
    {
        DefaultEventFormatter.ActiveSchema = null;
        Session?.Dispose();
    }
}
