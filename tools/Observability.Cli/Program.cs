using Observability.Cli.Commands.Top;
using Observability.Cli.Configuration;
using Observability.Cli.Tui;
using Spectre.Console.Cli;

// Check for direct bare interactive cockpit execution
if ((args.Length == 0 || (args.Length == 1 && (args[0] == "--tui" || args[0] == "-t"))) && !Console.IsOutputRedirected)
{
    return CockpitApp.Run(new TopSettings());
}

var app = new CommandApp();
app.Configure(CliAppConfigurator.Configure);

return app.Run(args);
