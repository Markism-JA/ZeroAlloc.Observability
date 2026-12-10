namespace Observability.Cli.Configuration;

public static class CliSocketResolver
{
    /// <summary>
    /// Resolves the candidate Unix Domain Socket path for a node, probing common standard
    /// and simulation socket locations before falling back to the standard scoped path.
    /// </summary>
    public static string ResolveClientSocket(ushort nodeId, string? appScope, string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            return Path.GetFullPath(explicitPath);
        }

        string? envSocket = Environment.GetEnvironmentVariable("ECHOES_CONTROL_SOCKET");
        if (!string.IsNullOrWhiteSpace(envSocket))
        {
            return Path.GetFullPath(envSocket);
        }

        string? envDir = Environment.GetEnvironmentVariable("ECHOES_NODE_SOCKET_DIR");
        if (!string.IsNullOrWhiteSpace(envDir))
        {
            return Path.Combine(envDir, $"ctrl_node{nodeId}.sock");
        }

        string scope = !string.IsNullOrWhiteSpace(appScope) ? appScope : "obs";

        // Probe real files on disk:
        string[] candidates =
        [
            Path.Combine($"/run/{scope}", $"ctrl_node{nodeId}.sock"),
            Path.Combine("/tmp", scope, $"ctrl_node{nodeId}.sock"),
            Path.Combine("/tmp", $"{scope}_control_node{nodeId}.sock"),
            Path.Combine("/tmp", $"echoes_control_node{nodeId}.sock"),
            Path.Combine("/tmp", $"ctrl_node{nodeId}.sock"),
            Path.Combine("/tmp", $"{scope}.{nodeId}.sock"),
        ];

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        // Fallback default path
        return Path.Combine("/tmp", scope, $"ctrl_node{nodeId}.sock");
    }
}
