using Observability.Cli.Commands.Common;
using Observability.Cli.Tui;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Top;

public sealed class TopCommand : Command<TopSettings>
{
    protected override int Execute(
        CommandContext context,
        TopSettings settings,
        CancellationToken cancellationToken
    )
    {
        if (Console.IsOutputRedirected)
        {
            AnsiConsole.MarkupLine(
                "[red]Error:[/] The cockpit dashboard requires an interactive TTY terminal."
            );
            return 1;
        }

        return CockpitApp.Run(settings);
    }
}
