using Observability.Cli.Configuration;
using Spectre.Console.Cli;
using Xunit;

namespace Observability.Cli.Tests;

public class CommandAppConfigurationTests
{
    private static CommandApp CreateApp()
    {
        var app = new CommandApp();
        app.Configure(CliAppConfigurator.Configure);
        return app;
    }

    public static IEnumerable<object[]> HelpCommandsData =>
        new List<string[]>
        {
            new[] { "--help" },
            new[] { "-h" },
            new[] { "init", "--help" },
            new[] { "doctor", "--help" },
            new[] { "nodes", "--help" },
            new[] { "nodes", "list", "--help" },
            new[] { "nodes", "ls", "--help" },
            new[] { "nodes", "show", "--help" },
            new[] { "nodes", "watch", "--help" },
            new[] { "tail", "--help" },
            new[] { "grep", "--help" },
            new[] { "metrics", "--help" },
            new[] { "metrics", "list", "--help" },
            new[] { "metrics", "show", "--help" },
            new[] { "metrics", "sweep", "--help" },
            new[] { "drivers", "--help" },
            new[] { "drivers", "list", "--help" },
            new[] { "drivers", "show", "--help" },
            new[] { "drivers", "sweep", "--help" },
            new[] { "daemon", "--help" },
            new[] { "daemon", "status", "--help" },
            new[] { "daemon", "events", "--help" },
            new[] { "daemon", "drivers", "--help" },
            new[] { "ctl", "--help" },
            new[] { "ctl", "status", "--help" },
            new[] { "ctl", "set-level", "--help" },
            new[] { "ctl", "set-highway", "--help" },
            new[] { "ctl", "clear", "--help" },
            new[] { "top", "--help" },
            new[] { "tui", "--help" },
            new[] { "cockpit", "--help" },
        }.Select(args => new object[] { args });

    [Theory]
    [MemberData(nameof(HelpCommandsData))]
    public void CommandApp_HelpCommands_ValidateAndReturnSuccess(string[] args)
    {
        var app = CreateApp();
        int exitCode = app.Run(args);

        Assert.Equal(0, exitCode);
    }
}
