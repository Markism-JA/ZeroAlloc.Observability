using Observability.Control.Client;
using Observability.Core;
using Observability.Core.Control;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Ctl;

public sealed class CtlStatusCommand : CtlCommandBase<CtlStatusSettings>
{
    protected override async Task<int> ExecuteAsync(
        CommandContext context,
        CtlStatusSettings settings,
        CancellationToken cancellationToken
    )
    {
        ushort nodeId = settings.NodeId ?? 0;
        await using var client = CreateClient(settings, nodeId);

        try
        {
            await client.ConnectAsync(cancellationToken);
            var timeout = TimeSpan.FromMilliseconds(settings.TimeoutMs);
            var ack = await client.QueryStateAsync(targetNodeId: nodeId, timeout: timeout, ct: cancellationToken);

            RenderAck(nodeId, "gate status query", in ack, settings.Json);
            return ack.StatusCode >= 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            return HandleConnectionException(ex, nodeId, settings.Json);
        }
    }
}
