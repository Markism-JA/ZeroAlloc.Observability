using Observability.Core.Control;

namespace Observability.Runtime.Control.Tests;

public class UdsEndpointResolverTests
{
    [Fact]
    public void ServerAndClientResolution_TargetSameDefaultLocation()
    {
        ushort nodeId = 2;
        string scope = "testapp";

        string serverPath = UdsEndpointResolver.ResolveServerSocketPath(nodeId, scope);
        string clientPath = UdsEndpointResolver.ResolveClientSocketPath(nodeId, scope);

        // When no socket exists yet, client resolution falls back to the default server candidate
        Assert.Equal(serverPath, clientPath);
        Assert.EndsWith($"ctrl_node{nodeId}.sock", serverPath);
        Assert.Contains(scope, serverPath);
    }
}
