using Observability.Control.Client;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Ctl;

public sealed class CtlClearCommand : CtlCommandBase<CtlClearSettings>
{
    protected override async Task<int> ExecuteAsync(
        CommandContext context,
        CtlClearSettings settings,
        CancellationToken cancellationToken
    )
    {
        await using var client = CreateClient(settings, settings.NodeId);

        try
        {
            await client.ConnectAsync(cancellationToken);
            var timeout = TimeSpan.FromMilliseconds(settings.TimeoutMs);
            var ack = await client.ResetOverridesAsync(
                highwayId: settings.HighwayId,
                targetNodeId: settings.NodeId,
                timeout: timeout,
                ct: cancellationToken
            );

            string targetDesc = settings.HighwayId > 0 ? $"Highway {settings.HighwayId} overrides cleared" : "all overrides cleared";
            RenderAck(settings.NodeId, targetDesc, in ack, settings.Json);
            return ack.StatusCode >= 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            return HandleConnectionException(ex, settings.NodeId, settings.Json);
        }
    }
}
