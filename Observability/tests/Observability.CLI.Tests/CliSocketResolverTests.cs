using Observability.Cli.Configuration;
using Xunit;

namespace Observability.Cli.Tests;

public class CliSocketResolverTests
{
    [Fact]
    public void ResolveClientSocket_DefaultFallback_ContainsNodeIdAndScope()
    {
        string socketPath = CliSocketResolver.ResolveClientSocket(nodeId: 4, appScope: "echotest");

        Assert.NotEmpty(socketPath);
        Assert.Contains("4", socketPath);
        Assert.EndsWith(".sock", socketPath);
    }

    [Fact]
    public void ResolveClientSocket_EnvironmentOverride_IsRespected()
    {
        string original = Environment.GetEnvironmentVariable("ECHOES_CONTROL_SOCKET") ?? string.Empty;
        try
        {
            Environment.SetEnvironmentVariable("ECHOES_CONTROL_SOCKET", "/custom/path/to/ctrl.sock");
            string resolved = CliSocketResolver.ResolveClientSocket(nodeId: 1, appScope: "default");
            Assert.Equal("/custom/path/to/ctrl.sock", resolved);
        }
        finally
        {
            Environment.SetEnvironmentVariable("ECHOES_CONTROL_SOCKET", string.IsNullOrEmpty(original) ? null : original);
        }
    }

    [Fact]
    public void ResolveClientSocket_DirectoryOverride_IsRespected()
    {
        string origDir = Environment.GetEnvironmentVariable("ECHOES_NODE_SOCKET_DIR") ?? string.Empty;
        string origSock = Environment.GetEnvironmentVariable("ECHOES_CONTROL_SOCKET") ?? string.Empty;
        try
        {
            Environment.SetEnvironmentVariable("ECHOES_CONTROL_SOCKET", null);
            Environment.SetEnvironmentVariable("ECHOES_NODE_SOCKET_DIR", "/var/run/custom_nodes");
            string resolved = CliSocketResolver.ResolveClientSocket(nodeId: 7, appScope: "default");
            Assert.StartsWith("/var/run/custom_nodes", resolved);
            Assert.Contains("node7.sock", resolved);
        }
        finally
        {
            Environment.SetEnvironmentVariable("ECHOES_NODE_SOCKET_DIR", string.IsNullOrEmpty(origDir) ? null : origDir);
            Environment.SetEnvironmentVariable("ECHOES_CONTROL_SOCKET", string.IsNullOrEmpty(origSock) ? null : origSock);
        }
    }
}
