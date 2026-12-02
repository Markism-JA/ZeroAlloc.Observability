using System.Text.Json;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Config;

public sealed class InitCommand : Command<InitSettings>
{
    protected override int Execute(
        CommandContext context,
        InitSettings settings,
        CancellationToken cancellationToken
    )
    {
        string targetPath = Path.Combine(Environment.CurrentDirectory, "obs.config.json");

        if (File.Exists(targetPath) && !settings.Force)
        {
            AnsiConsole.MarkupLine(
                $"[red]Error:[/] [white]{targetPath}[/] already exists. Use [cyan]--force[/] to overwrite."
            );
            return 1;
        }

        var config = new
        {
            appScope = settings.Scope,
            segmentPrefix = settings.Prefix,
            schemaPath = settings.SchemaPath,
            defaultNodeId = 1,
        };

        string json = JsonSerializer.Serialize(
            config,
            new JsonSerializerOptions { WriteIndented = true }
        );
        File.WriteAllText(targetPath, json);

        AnsiConsole.MarkupLine(
            $"[green]✓[/] Created [bold white]obs.config.json[/] in [cyan]{Environment.CurrentDirectory}[/]"
        );
        return 0;
    }
}
