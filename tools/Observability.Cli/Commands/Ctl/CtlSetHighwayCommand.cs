using Observability.Control.Client;
using Observability.Core;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Ctl;

public sealed class CtlSetHighwayCommand : CtlCommandBase<CtlSetHighwaySettings>
{
    protected override async Task<int> ExecuteAsync(
        CommandContext context,
        CtlSetHighwaySettings settings,
        CancellationToken cancellationToken
    )
    {
        if (!TryParseLevel(settings.Level, out var level))
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] Unknown diagnostic severity level '[white]{settings.Level}[/]'. Valid: Trace, Debug, Info, Warn, Error, Critical, Off.");
            return 1;
        }

        await using var client = CreateClient(settings, settings.NodeId);

        try
        {
            await client.ConnectAsync(cancellationToken);
            var timeout = TimeSpan.FromMilliseconds(settings.TimeoutMs);
            var ack = await client.SetHighwayLevelAsync(
                highwayId: settings.HighwayId,
                level: (byte)level,
                targetNodeId: settings.NodeId,
                timeout: timeout,
                ct: cancellationToken
            );

            RenderAck(settings.NodeId, $"Highway {settings.HighwayId} level set to {level}", in ack, settings.Json);
            return ack.StatusCode >= 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            return HandleConnectionException(ex, settings.NodeId, settings.Json);
        }
    }
}
