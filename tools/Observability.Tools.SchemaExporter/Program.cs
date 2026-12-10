using Spectre.Console;
using Spectre.Console.Cli;

namespace Observability.Tools.SchemaExporter;

public static class Program
{
    public static int Main(string[] args)
    {
        var app = new CommandApp<ExportCommand>();

        app.Configure(config =>
        {
            config.SetApplicationName("schema-exporter");
            config.SetApplicationVersion("1.0.0");

            // Replace the low-contrast default help renderer
            config.SetHelpProvider(new CustomHelpProvider());

#if DEBUG
            config.PropagateExceptions();
#endif
        });

        try
        {
            return app.Run(args);
        }
        catch (CommandParseException ex)
        {
            AnsiConsole.MarkupLine($"[bold red]ARGUMENT ERROR:[/] {ex.Message}");
            return ExportCommand.ExitArgumentError;
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"[bold red]FATAL ERROR:[/] {ex.Message}");
            return ExportCommand.ExitManifestError;
        }
    }
}
