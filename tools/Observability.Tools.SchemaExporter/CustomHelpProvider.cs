using Spectre.Console;
using Spectre.Console.Cli.Help;
using Spectre.Console.Rendering;

namespace Observability.Tools.SchemaExporter;

public sealed class CustomHelpProvider : IHelpProvider
{
    public IEnumerable<IRenderable> Write(ICommandModel model, ICommandInfo? command)
    {
        var grid = new Grid().AddColumn();

        // ----------------------------------------------------
        // USAGE
        // ----------------------------------------------------
        grid.AddRow(
            new Markup(
                "[bold yellow]Usage:[/]  [bold white]schema-exporter[/] [dim][[TARGETS...]][/] [dim][[OPTIONS]][/]\n"
            )
        );
        grid.AddRow(
            new Markup(
                "Universal 32-bit telemetry, egress driver manifest, and ClickHouse DDL exporter.\n"
            )
        );

        // ----------------------------------------------------
        // ARGUMENTS
        // ----------------------------------------------------
        grid.AddRow(new Markup("[bold yellow]Arguments:[/]"));
        var argsTable = new Table()
            .NoBorder()
            .HideHeaders()
            .AddColumn(new TableColumn("Arg").PadRight(4))
            .AddColumn(new TableColumn("Desc"));

        argsTable.AddRow(
            "  [white][[TARGETS]][/]",
            "One or more .csproj or .dll target paths to evaluate"
        );
        grid.AddRow(argsTable);
        grid.AddRow(new Markup(""));

        // ----------------------------------------------------
        // OPTIONS
        // ----------------------------------------------------
        grid.AddRow(new Markup("[bold yellow]Options:[/]"));
        var optionsTable = new Table()
            .NoBorder()
            .HideHeaders()
            .AddColumn(new TableColumn("Flag").PadRight(4))
            .AddColumn(new TableColumn("Default").PadRight(4))
            .AddColumn(new TableColumn("Description"));

        optionsTable.AddRow(
            "  [cyan]-p[/], [cyan]--project[/] [white]<PATH>[/]",
            "",
            "Target project file (.csproj). Multiple allowed."
        );
        optionsTable.AddRow(
            "  [cyan]-a[/], [cyan]--assembly[/] [white]<PATH>[/]",
            "",
            "Target compiled assembly (.dll). Multiple allowed."
        );
        optionsTable.AddRow(
            "  [cyan]-c[/], [cyan]--configuration[/] [white]<CONFIG>[/]",
            "[dim]Debug[/]",
            "Build configuration (Debug or Release)"
        );
        optionsTable.AddRow(
            "  [cyan]-b[/], [cyan]--build[/]",
            "",
            "Automatically run 'dotnet build' if binaries are missing"
        );
        optionsTable.AddRow(
            "  [cyan]-t[/], [cyan]-o[/], [cyan]--telemetry-output[/] [white]<PATH>[/]",
            "[dim]./telemetry-schema.json[/]",
            "Destination path for telemetry schema (events & metrics)"
        );
        optionsTable.AddRow(
            "  [cyan]-d[/], [cyan]--driver-output[/] [white]<PATH>[/]",
            "[dim]./egress-manifest.json[/]",
            "Destination path for egress driver manifest"
        );
        optionsTable.AddRow(
            "  [cyan]-s[/], [cyan]--sql-output[/] [white]<PATH>[/]",
            "",
            "Optional destination path to export ClickHouse DDL SQL"
        );
        optionsTable.AddRow(
            "  [cyan]-u[/], [cyan]--unified-output[/] [white]<PATH>[/]",
            "",
            "Optional destination path for consolidated unified schema"
        );
        optionsTable.AddRow(
            "  [cyan]-v[/], [cyan]--verify-only[/]",
            "",
            "Verifies disk schemas match assemblies without writing (exit 4 on drift)"
        );
        optionsTable.AddRow(
            "      [cyan]--minify[/]",
            "",
            "Minifies output JSON (strips indentation and whitespace)"
        );
        optionsTable.AddRow(
            "  [cyan]-q[/], [cyan]--silent[/]",
            "",
            "Suppresses console output except for fatal errors"
        );
        optionsTable.AddRow("  [cyan]-h[/], [cyan]--help[/]", "", "Print help information");

        grid.AddRow(optionsTable);
        grid.AddRow(new Markup(""));

        // ----------------------------------------------------
        // EXAMPLES
        // ----------------------------------------------------
        grid.AddRow(new Markup("[bold yellow]Examples:[/]"));
        grid.AddRow(
            new Markup("  [dim]$[/] [white]schema-exporter[/] artifacts/Engine.Telemetry.dll")
        );
        grid.AddRow(
            new Markup(
                "  [dim]$[/] [white]schema-exporter[/] src/Engine.csproj [cyan]-c[/] Release [cyan]-b[/]"
            )
        );
        grid.AddRow(
            new Markup(
                "  [dim]$[/] [white]schema-exporter[/] [cyan]-a[/] Engine.Telemetry.dll [cyan]-t[/] schemas/telemetry.json [cyan]-d[/] schemas/egress.json"
            )
        );
        grid.AddRow(
            new Markup(
                "  [dim]$[/] [white]schema-exporter[/] [cyan]-a[/] Engine.Telemetry.dll [cyan]--verify-only[/] [dim]# CI gate mode[/]"
            )
        );

        return [grid];
    }
}
