using System.Text.Json;

namespace Observability.Cli.Configuration;

public static class ProjectConfigResolver
{
    public const string ConfigFileName = "obs.config.json";

    public static ObsConfig Resolve(
        string? explicitConfigPath = null,
        string? explicitSchemaPath = null
    )
    {
        // 1. Resolve Config File Path:
        // Priority: Explicit parameter -> Raw CLI flag -> Environment variable -> Upward traversal
        string? configFilePath =
            explicitConfigPath
            ?? ExtractArgValue("--config")
            ?? Environment.GetEnvironmentVariable("OBS_CONFIG");

        if (string.IsNullOrEmpty(configFilePath))
        {
            configFilePath = FindConfigFileUpwards(Environment.CurrentDirectory);
        }

        ObsConfig config;

        if (!string.IsNullOrEmpty(configFilePath) && File.Exists(configFilePath))
        {
            try
            {
                string json = File.ReadAllText(configFilePath);
                config =
                    JsonSerializer.Deserialize<ObsConfig>(
                        json,
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true }
                    ) ?? new ObsConfig();
                config.ConfigFilePath = Path.GetFullPath(configFilePath);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(
                    $"\u001b[33mWarning: Failed to parse '{configFilePath}': {ex.Message}. Using defaults.\u001b[0m"
                );
                config = new ObsConfig();
            }
        }
        else
        {
            config = new ObsConfig();
        }

        // 2. Resolve Schema File Path:
        // Priority: Explicit parameter -> Raw CLI flag -> Environment variable -> Config property -> Conventional probe
        string? schemaCandidate =
            explicitSchemaPath
            ?? ExtractArgValue("--schema")
            ?? Environment.GetEnvironmentVariable("OBS_SCHEMA")
            ?? config.SchemaPath;

        if (!string.IsNullOrEmpty(schemaCandidate))
        {
            string baseDir =
                config.ConfigFilePath != null
                    ? Path.GetDirectoryName(config.ConfigFilePath)!
                    : Environment.CurrentDirectory;

            string fullSchemaPath = Path.GetFullPath(schemaCandidate, baseDir);
            if (File.Exists(fullSchemaPath))
            {
                config.ResolvedSchemaPath = fullSchemaPath;
            }
        }
        else
        {
            // 3. Conventional relative probing
            string[] conventions =
            [
                "manifests/telemetry-schema.json",
                "telemetry-schema.json",
                "artifacts/telemetry-schema.json",
            ];

            foreach (var rel in conventions)
            {
                string probe = Path.Combine(Environment.CurrentDirectory, rel);
                if (File.Exists(probe))
                {
                    config.ResolvedSchemaPath = Path.GetFullPath(probe);
                    break;
                }
            }
        }

        // 3. Resolve Egress Manifest Path (drivers, custom slots, errors)
        string? egressCandidate =
            ExtractArgValue("--egress-manifest")
            ?? Environment.GetEnvironmentVariable("OBS_EGRESS_MANIFEST")
            ?? config.EgressManifestPath;

        if (!string.IsNullOrEmpty(egressCandidate))
        {
            string baseDir =
                config.ConfigFilePath != null
                    ? Path.GetDirectoryName(config.ConfigFilePath)!
                    : Environment.CurrentDirectory;

            string fullEgressPath = Path.GetFullPath(egressCandidate, baseDir);
            if (File.Exists(fullEgressPath))
            {
                config.ResolvedEgressManifestPath = fullEgressPath;
            }
        }
        else
        {
            string[] egressConventions =
            [
                "manifests/egress-manifest.json",
                "egress-manifest.json",
                "artifacts/egress-manifest.json",
            ];

            foreach (var rel in egressConventions)
            {
                string probe = Path.Combine(Environment.CurrentDirectory, rel);
                if (File.Exists(probe))
                {
                    config.ResolvedEgressManifestPath = Path.GetFullPath(probe);
                    break;
                }
            }
        }

        return config;
    }

    private static string? ExtractArgValue(string flag)
    {
        string[] args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }
        return null;
    }

    private static string? FindConfigFileUpwards(string startDirectory)
    {
        var dir = new DirectoryInfo(startDirectory);

        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, ConfigFileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            // Stop walking if git repository root is reached
            if (Directory.Exists(Path.Combine(dir.FullName, ".git")))
            {
                break;
            }

            dir = dir.Parent;
        }

        return null;
    }
}
