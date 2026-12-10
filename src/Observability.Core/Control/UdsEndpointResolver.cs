namespace Observability.Core.Control;

public static class UdsEndpointResolver
{
    public const string DefaultAppScope = "obs";

    /// <summary>
    /// Resolves the socket path for a client attempting to connect to a running node.
    /// Checks preferred locations (/run) before falling back to temporary directories (/tmp).
    /// </summary>
    public static string ResolveClientSocketPath(ushort nodeId, string appScope = DefaultAppScope)
    {
        string scope = SanitizeScope(appScope);

        if (OperatingSystem.IsWindows())
        {
            return Path.Combine(Path.GetTempPath(), scope, $"ctrl_node{nodeId}.sock");
        }

        // On Linux/macOS: Check if the runtime bound to /run first
        string runPath = Path.Combine($"/run/{scope}", $"ctrl_node{nodeId}.sock");
        if (File.Exists(runPath))
        {
            return runPath;
        }

        // Fall back to /tmp
        return Path.Combine("/tmp", scope, $"ctrl_node{nodeId}.sock");
    }

    /// <summary>
    /// Resolves the socket path for the server to bind and listen on.
    /// Prefers /run if writable, falling back to /tmp.
    /// </summary>
    public static string ResolveServerSocketPath(ushort nodeId, string appScope = DefaultAppScope)
    {
        string scope = SanitizeScope(appScope);

        if (OperatingSystem.IsWindows())
        {
            return Path.Combine(Path.GetTempPath(), scope, $"ctrl_node{nodeId}.sock");
        }

        const string runRoot = "/run";
        string runDir = Path.Combine(runRoot, scope);

        try
        {
            if (
                Directory.Exists(runDir)
                || (Directory.Exists(runRoot) && CanCreateDirectory(runDir))
            )
            {
                return Path.Combine(runDir, $"ctrl_node{nodeId}.sock");
            }
        }
        catch
        {
            /* fallback to /tmp */
        }

        return Path.Combine("/tmp", scope, $"ctrl_node{nodeId}.sock");
    }

    private static string SanitizeScope(string? appScope) =>
        string.IsNullOrWhiteSpace(appScope) ? DefaultAppScope : appScope.Trim().ToLowerInvariant();

    private static bool CanCreateDirectory(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
