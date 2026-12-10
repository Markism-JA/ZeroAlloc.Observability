using Observability.Cli.Configuration;
using Observability.TelemetryManifest.Schema.Repository;
using Spectre.Console;
using Spectre.Console.Cli.Help;
using Spectre.Console.Rendering;

namespace Observability.Cli.Formatting;

public sealed class ObsHelpProvider : IHelpProvider
{
    public IEnumerable<IRenderable> Write(ICommandModel model, ICommandInfo? command)
    {
        var grid = new Grid().AddColumn();
        string commandPath = command != null ? GetCommandPath(command) : string.Empty;

        // ----------------------------------------------------
        // 0. DYNAMIC ENVIRONMENT & SCHEMA RESOLUTION
        // ----------------------------------------------------
        var config = ProjectConfigResolver.Resolve();
        SchemaRepository? schema = null;
        if (!string.IsNullOrEmpty(config.ResolvedSchemaPath))
        {
            try
            {
                schema = SchemaRepository.Load(config.ResolvedSchemaPath);
            }
            catch
            {
                // Degrade gracefully if the schema cannot be parsed
            }
        }

        // Render project context banner
        if (config.ConfigFilePath != null || schema != null)
        {
            string cfgName =
                config.ConfigFilePath != null
                    ? Path.GetFileName(config.ConfigFilePath)
                    : "none (default)";
            string schemaName =
                schema != null
                    ? $"{Path.GetFileName(config.ResolvedSchemaPath)} ({schema.EventsCount} events, {schema.MetricsCount} metrics)"
                    : "none (raw hex mode)";

            grid.AddRow(
                new Markup(
                    $"[dim]CONTEXT:[/] [silver]Config:[/] [cyan]{cfgName}[/] [silver]| Schema:[/] [cyan]{schemaName}[/]\n"
                )
            );
        }

        // ----------------------------------------------------
        // 1. USAGE
        // ----------------------------------------------------
        grid.AddRow(new Markup("[bold yellow]USAGE:[/]"));

        if (command == null)
        {
            grid.AddRow(
                new Markup("  [bold white]obs-cli[/] [cyan]<COMMAND>[/] [dim][[OPTIONS]][/]\n")
            );
        }
        else
        {
            string subCmdHint =
                command.Commands.Count > 0 ? " [cyan]<SUBCOMMAND>[/]" : string.Empty;
            string argsHint = GetArgumentHint(commandPath);
            grid.AddRow(
                new Markup(
                    $"  [bold white]obs-cli[/] [aqua]{commandPath}[/]{subCmdHint}{argsHint} [dim][[OPTIONS]][/]\n"
                )
            );
        }

        // ----------------------------------------------------
        // 2. DESCRIPTION
        // ----------------------------------------------------
        if (command != null && !string.IsNullOrWhiteSpace(command.Description))
        {
            grid.AddRow(new Markup($"[silver]{command.Description}[/]\n"));
        }
        else if (command == null)
        {
            grid.AddRow(
                new Markup(
                    "[silver]High-performance observability telemetry reader and control cockpit.[/]\n"
                )
            );
        }

        // ----------------------------------------------------
        // 3. EXAMPLES
        // ----------------------------------------------------
        var examples = command?.Examples ?? model.Examples;
        if (examples.Count > 0)
        {
            grid.AddRow(new Markup("[bold yellow]EXAMPLES:[/]"));
            string cmdPrefix = command != null ? $"obs-cli {commandPath}" : "obs-cli";

            foreach (var example in examples)
            {
                string renderedArgs = string.Join(" ", example.Select(FormatExampleToken));
                string fullLine = string.IsNullOrWhiteSpace(renderedArgs)
                    ? $"  [bold white]{cmdPrefix}[/]"
                    : $"  [bold white]{cmdPrefix}[/] {renderedArgs}";

                grid.AddRow(new Markup(fullLine));
            }
            grid.AddRow(new Markup(""));
        }

        // ----------------------------------------------------
        // 4. SUBCOMMANDS / COMMANDS TABLE
        // ----------------------------------------------------
        var subCommands = (command?.Commands ?? model.Commands).Where(c => !c.IsHidden).ToList();

        if (subCommands.Count > 0)
        {
            grid.AddRow(
                new Markup(
                    command == null ? "[bold yellow]COMMANDS:[/]" : "[bold yellow]SUBCOMMANDS:[/]"
                )
            );

            var cmdTable = new Table()
                .NoBorder()
                .HideHeaders()
                .AddColumn(new TableColumn("Command").PadRight(4))
                .AddColumn(new TableColumn("Description"));

            foreach (var cmd in subCommands)
            {
                cmdTable.AddRow(
                    $"  [bold cyan]{cmd.Name}[/]",
                    $"[silver]{cmd.Description ?? string.Empty}[/]"
                );
            }

            grid.AddRow(cmdTable);
            grid.AddRow(new Markup(""));
        }

        // ----------------------------------------------------
        // 5. ARGUMENTS TABLE
        // ----------------------------------------------------
        if (HasArguments(commandPath))
        {
            grid.AddRow(new Markup("[bold yellow]ARGUMENTS:[/]"));

            var argTable = new Table()
                .NoBorder()
                .HideHeaders()
                .AddColumn(new TableColumn("Argument").PadRight(4))
                .AddColumn(new TableColumn("Required").PadRight(4))
                .AddColumn(new TableColumn("Description"));

            PopulateArguments(argTable, commandPath);

            grid.AddRow(argTable);
            grid.AddRow(new Markup(""));
        }

        // ----------------------------------------------------
        // 6. OPTIONS TABLE
        // ----------------------------------------------------
        grid.AddRow(new Markup("[bold yellow]OPTIONS:[/]"));

        var optTable = new Table()
            .NoBorder()
            .HideHeaders()
            .AddColumn(new TableColumn("Option").PadRight(4))
            .AddColumn(new TableColumn("Default").PadRight(4))
            .AddColumn(new TableColumn("Description"));

        // Global help flag always available
        optTable.AddRow("  [cyan]-h[/], [cyan]--help[/]", "", "[silver]Prints help information[/]");

        PopulateOptions(optTable, commandPath, schema);

        grid.AddRow(optTable);

        return [grid];
    }

    private static string GetCommandPath(ICommandInfo command)
    {
        var parts = new List<string>();
        for (ICommandContainer? curr = command; curr is ICommandInfo cmd; curr = cmd.Parent)
        {
            parts.Add(cmd.Name);
        }
        parts.Reverse();
        return string.Join(" ", parts);
    }

    private static string GetArgumentHint(string commandPath) =>
        commandPath switch
        {
            "nodes show" => " [yellow]<nodeId>[/]",
            "metrics show" => " [yellow]<METRIC>[/]",
            "drivers show" => " [yellow]<DRIVER>[/]",
            "ctl status" => " [yellow][[nodeId]][/]",
            "ctl set-level" => " [yellow]<nodeId>[/] [yellow]<LEVEL>[/]",
            "ctl set-highway" => " [yellow]<nodeId>[/] [yellow]<HIGHWAY>[/] [yellow]<LEVEL>[/]",
            "ctl clear" => " [yellow]<nodeId>[/]",
            _ => string.Empty,
        };

    private static bool HasArguments(string commandPath) =>
        commandPath switch
        {
            "nodes show" or "metrics show" or "drivers show" or "ctl status" or "ctl set-level" or "ctl set-highway" or "ctl clear" => true,
            _ => false,
        };

    private static void PopulateArguments(Table table, string commandPath)
    {
        if (commandPath == "nodes show")
        {
            table.AddRow(
                "  [yellow]<nodeId>[/]",
                "[red]*[/]",
                "[silver]The logical Node ID to inspect[/]"
            );
        }
        else if (commandPath == "metrics show")
        {
            table.AddRow(
                "  [yellow]<METRIC>[/]",
                "[red]*[/]",
                "[silver]Metric struct name (e.g. WorldSimulationMetric) or numeric Type ID[/]"
            );
        }
        else if (commandPath == "drivers show")
        {
            table.AddRow(
                "  [yellow]<DRIVER>[/]",
                "[red]*[/]",
                "[silver]Egress driver name (e.g. clickhouse, questdb) or numeric Driver ID (0-63)[/]"
            );
        }
        else if (commandPath == "ctl status")
        {
            table.AddRow(
                "  [yellow][[nodeId]][/]",
                "[dim]opt[/]",
                "[silver]Target logical Node ID (default: 0)[/]"
            );
        }
        else if (commandPath == "ctl set-level")
        {
            table.AddRow(
                "  [yellow]<nodeId>[/]",
                "[red]*[/]",
                "[silver]Target logical Node ID[/]"
            );
            table.AddRow(
                "  [yellow]<LEVEL>[/]",
                "[red]*[/]",
                "[silver]Severity level name (Trace, Debug, Info, Warn, Error, Critical, Off) or numeric (0-6)[/]"
            );
        }
        else if (commandPath == "ctl set-highway")
        {
            table.AddRow(
                "  [yellow]<nodeId>[/]",
                "[red]*[/]",
                "[silver]Target logical Node ID[/]"
            );
            table.AddRow(
                "  [yellow]<HIGHWAY>[/]",
                "[red]*[/]",
                "[silver]Target execution highway ID (1-254)[/]"
            );
            table.AddRow(
                "  [yellow]<LEVEL>[/]",
                "[red]*[/]",
                "[silver]Severity level name (Trace, Debug, Info, Warn, Error, Critical, Off) or numeric (0-6)[/]"
            );
        }
        else if (commandPath == "ctl clear")
        {
            table.AddRow(
                "  [yellow]<nodeId>[/]",
                "[red]*[/]",
                "[silver]Target logical Node ID[/]"
            );
        }
    }

    private static void PopulateOptions(Table table, string commandPath, SchemaRepository? schema)
    {
        switch (commandPath)
        {
            case "doctor":
                table.AddRow(
                    "  [cyan]-v[/], [cyan]--verbose[/]",
                    "",
                    "[silver]Show detailed passing checks and partition alignments[/]"
                );
                table.AddRow(
                    "  [cyan]-j[/], [cyan]--json[/]",
                    "",
                    "[silver]Format output as machine-readable JSON for CI/CD pipelines[/]"
                );
                AddCommonConfigOptions(table);
                break;
            case "init":
                table.AddRow(
                    "  [cyan]-s[/], [cyan]--scope[/] [yellow]<name>[/]",
                    "[dim](echoes)[/]",
                    "[silver]Application scope name[/]"
                );
                table.AddRow(
                    "  [cyan]-p[/], [cyan]--prefix[/] [yellow]<name>[/]",
                    "[dim](echoes)[/]",
                    "[silver]Shared memory segment prefix in /dev/shm[/]"
                );
                table.AddRow(
                    "      [cyan]--schema[/] [yellow]<path>[/]",
                    "[dim](manifests/...)[/]",
                    "[silver]Default path to telemetry-schema.json[/]"
                );
                table.AddRow(
                    "  [cyan]-f[/], [cyan]--force[/]",
                    "",
                    "[silver]Overwrite existing obs.config.json file[/]"
                );
                break;

            case "nodes list":
                table.AddRow(
                    "  [cyan]-a[/], [cyan]--all[/]",
                    "",
                    "[silver]Display all slots including detached and dead nodes[/]"
                );
                table.AddRow(
                    "  [cyan]-j[/], [cyan]--json[/]",
                    "",
                    "[silver]Format output as a machine-readable JSON array[/]"
                );
                AddCommonConfigOptions(table);
                break;

            case "nodes show":
                table.AddRow(
                    "  [cyan]-j[/], [cyan]--json[/]",
                    "",
                    "[silver]Format output as a machine-readable JSON object[/]"
                );
                AddCommonConfigOptions(table);
                break;

            case "nodes watch":
                table.AddRow(
                    "  [cyan]-a[/], [cyan]--all[/]",
                    "",
                    "[silver]Monitor all slots including unmapped and heartbeat-expired slots[/]"
                );
                table.AddRow(
                    "  [cyan]-i[/], [cyan]--interval[/] [yellow]<ms>[/]",
                    "[dim](1000)[/]",
                    "[silver]Topology poll polling interval in milliseconds[/]"
                );
                table.AddRow(
                    "  [cyan]-j[/], [cyan]--json[/]",
                    "",
                    "[silver]Stream topology transitions as newline-delimited JSON objects[/]"
                );
                AddCommonConfigOptions(table);
                break;
            case "daemon status":
                table.AddRow(
                    "  [cyan]-n[/], [cyan]--node[/] [yellow]<nodeId>[/]",
                    "",
                    "[silver]Target specific Node ID (default: all discovered nodes)[/]"
                );
                table.AddRow(
                    "  [cyan]-w[/], [cyan]--watch[/]",
                    "",
                    "[silver]Continuously sample and refresh daemon metrics[/]"
                );
                table.AddRow(
                    "      [cyan]--interval[/] [yellow]<ms>[/]",
                    "[dim](500)[/]",
                    "[silver]Refresh interval in milliseconds[/]"
                );
                table.AddRow(
                    "  [cyan]-j[/], [cyan]--json[/]",
                    "",
                    "[silver]Format output as a machine-readable JSON array[/]"
                );
                AddCommonConfigOptions(table);
                break;

            case "daemon events":
                table.AddRow(
                    "  [cyan]-n[/], [cyan]--node[/] [yellow]<nodeId>[/]",
                    "",
                    "[silver]Target specific Node ID (default: all discovered nodes)[/]"
                );
                table.AddRow(
                    "  [cyan]-d[/], [cyan]--driver[/] [yellow]<driver>[/]",
                    "",
                    "[silver]Filter by egress driver name or numeric ID[/]"
                );
                table.AddRow(
                    "  [cyan]-e[/], [cyan]--errors[/]",
                    "",
                    "[silver]Filter only driver error/failure diagnostic events[/]"
                );
                table.AddRow(
                    "      [cyan]--min-failures[/] [yellow]<n>[/]",
                    "",
                    "[silver]Filter events where consecutive driver failures >= n[/]"
                );
                table.AddRow(
                    "  [cyan]-f[/], [cyan]--follow[/]",
                    "",
                    "[silver]Follow live daemon diagnostic stream continuously[/]"
                );
                table.AddRow(
                    "      [cyan]--poll-interval[/] [yellow]<ms>[/]",
                    "[dim](10)[/]",
                    "[silver]Polling delay in milliseconds when queue is idle[/]"
                );
                table.AddRow(
                    "  [cyan]-j[/], [cyan]--json[/]",
                    "",
                    "[silver]Format output as newline-delimited JSON objects[/]"
                );
                AddCommonConfigOptions(table);
                break;

            case "drivers list":
                table.AddRow(
                    "  [cyan]-n[/], [cyan]--node[/] [yellow]<nodeId>[/]",
                    "",
                    "[silver]Target specific Node ID (default: all active nodes)[/]"
                );
                table.AddRow(
                    "  [cyan]-d[/], [cyan]--driver[/] [yellow]<driver>[/]",
                    "",
                    "[silver]Filter by driver name or ID[/]"
                );
                table.AddRow(
                    "  [cyan]-j[/], [cyan]--json[/]",
                    "",
                    "[silver]Format output as machine-readable JSON array[/]"
                );
                AddCommonConfigOptions(table);
                break;

            case "drivers show":
                table.AddRow(
                    "  [cyan]-n[/], [cyan]--node[/] [yellow]<nodeId>[/]",
                    "",
                    "[silver]Target specific Node ID (default: first active node)[/]"
                );
                table.AddRow(
                    "  [cyan]-w[/], [cyan]--watch[/]",
                    "",
                    "[silver]Continuously sample driver metrics at refresh interval[/]"
                );
                table.AddRow(
                    "      [cyan]--interval[/] [yellow]<ms>[/]",
                    "[dim](500)[/]",
                    "[silver]Watch refresh interval in milliseconds[/]"
                );
                table.AddRow(
                    "  [cyan]-j[/], [cyan]--json[/]",
                    "",
                    "[silver]Format output as machine-readable JSON object[/]"
                );
                AddCommonConfigOptions(table);
                break;

            case "drivers sweep":
                table.AddRow(
                    "  [cyan]-n[/], [cyan]--node[/] [yellow]<nodeId>[/]",
                    "",
                    "[silver]Target specific Node ID (default: all active nodes)[/]"
                );
                table.AddRow(
                    "  [cyan]-d[/], [cyan]--driver[/] [yellow]<driver>[/]",
                    "",
                    "[silver]Filter by driver name or ID[/]"
                );
                table.AddRow(
                    "  [cyan]-m[/], [cyan]--mutated[/]",
                    "",
                    "[silver]Sweep only driver slots with modified sequence counters[/]"
                );
                table.AddRow(
                    "  [cyan]-c[/], [cyan]--continuous[/]",
                    "",
                    "[silver]Continuously sweep driver metrics[/]"
                );
                table.AddRow(
                    "      [cyan]--only-traffic[/]",
                    "",
                    "[silver]Filter only drivers with non-zero egress traffic/messages[/]"
                );
                table.AddRow(
                    "      [cyan]--only-errors[/]",
                    "",
                    "[silver]Filter only drivers with error or failure counts > 0[/]"
                );
                table.AddRow(
                    "      [cyan]--interval[/] [yellow]<ms>[/]",
                    "[dim](1000)[/]",
                    "[silver]Sweep interval in milliseconds[/]"
                );
                table.AddRow(
                    "  [cyan]-j[/], [cyan]--json[/]",
                    "",
                    "[silver]Format output as machine-readable JSON array[/]"
                );
                AddCommonConfigOptions(table);
                break;

            case "ctl status":
            case "ctl set-level":
            case "ctl set-highway":
            case "ctl clear":
                if (commandPath == "ctl clear")
                {
                    table.AddRow(
                        "  [cyan]-w[/], [cyan]--highway[/] [yellow]<id>[/]",
                        "[dim](0)[/]",
                        "[silver]Highway ID to clear (0 = clear all global and lane overrides)[/]"
                    );
                }
                table.AddRow(
                    "      [cyan]--scope[/] [yellow]<name>[/]",
                    "[dim](obs)[/]",
                    "[silver]Diagnostic control plane UDS scope identifier[/]"
                );
                table.AddRow(
                    "      [cyan]--socket[/] [yellow]<path>[/]",
                    "",
                    "[silver]Direct filesystem path to UNIX domain socket override[/]"
                );
                table.AddRow(
                    "      [cyan]--timeout[/] [yellow]<ms>[/]",
                    "[dim](2000)[/]",
                    "[silver]RPC request timeout in milliseconds[/]"
                );
                table.AddRow(
                    "  [cyan]-j[/], [cyan]--json[/]",
                    "",
                    "[silver]Format response wire frame as machine-readable JSON[/]"
                );
                break;
            case "metrics list":
                table.AddRow(
                    "  [cyan]-j[/], [cyan]--json[/]",
                    "",
                    "[silver]Format output as a machine-readable JSON array[/]"
                );
                AddCommonConfigOptions(table);
                break;
            case "top":
                table.AddRow(
                    "  [cyan]-n[/], [cyan]--node[/] [yellow]<nodeId>[/]",
                    "",
                    "[silver]Focus cockpit dashboard on specific Node ID[/]"
                );
                table.AddRow(
                    "  [cyan]-l[/], [cyan]--min-level[/] [yellow]<level>[/]",
                    "[dim](Info)[/]",
                    "[silver]Minimum severity for rolling event stream[/]"
                );
                table.AddRow(
                    "      [cyan]--interval[/] [yellow]<ms>[/]",
                    "[dim](250)[/]",
                    "[silver]Cockpit refresh interval in milliseconds[/]"
                );
                table.AddRow(
                    "      [cyan]--mock[/]",
                    "",
                    "[silver]Launch cockpit in simulated mock mode with synthetic cluster telemetry[/]"
                );
                table.AddRow(
                    "      [cyan]--history-path[/] [yellow]<path>[/]",
                    "",
                    "[silver]Custom file path to store/reload persistent session telemetry history[/]"
                );
                table.AddRow(
                    "      [cyan]--no-history[/]",
                    "",
                    "[silver]Disable loading or saving persistent event history across runs[/]"
                );
                AddCommonConfigOptions(table);
                break;
            case "metrics show":
                table.AddRow(
                    "  [cyan]-n[/], [cyan]--node[/] [yellow]<nodeId>[/]",
                    "",
                    "[silver]Target specific Node ID (default: all active nodes)[/]"
                );
                table.AddRow(
                    "  [cyan]-w[/], [cyan]--watch[/]",
                    "",
                    "[silver]Continuously refresh the snapshot view[/]"
                );
                table.AddRow(
                    "      [cyan]--interval[/] [yellow]<ms>[/]",
                    "[dim](500)[/]",
                    "[silver]Watch polling refresh interval in milliseconds[/]"
                );
                table.AddRow(
                    "  [cyan]-j[/], [cyan]--json[/]",
                    "",
                    "[silver]Format output as a machine-readable JSON array[/]"
                );
                AddCommonConfigOptions(table);
                break;
            case "tail":
            case "grep":
                // Dynamic event name documentation if the schema is loaded
                string eventHelp = "[silver]Filter by event method name[/]";
                if (schema is { EventsCount: > 0 })
                {
                    eventHelp =
                        $"[silver]Filter by event method name (e.g. [cyan]PeerConnected[/], [cyan]CombatHit[/])[/]";
                }

                table.AddRow("  [cyan]-e[/], [cyan]--event[/] [yellow]<name>[/]", "", eventHelp);
                table.AddRow(
                    "  [cyan]-l[/], [cyan]--level[/] [yellow]<level>[/]",
                    "[dim](Trace)[/]",
                    "[silver]Minimum diagnostic severity level[/]"
                );
                table.AddRow(
                    "      [cyan]--max-level[/] [yellow]<level>[/]",
                    "[dim](Critical)[/]",
                    "[silver]Maximum diagnostic severity level[/]"
                );
                table.AddRow(
                    "  [cyan]-g[/], [cyan]--grep[/] [yellow]<pattern>[/]",
                    "",
                    "[silver]Case-aware text pattern search inside event payload[/]"
                );
                table.AddRow(
                    "  [cyan]-i[/], [cyan]--ignore-case[/]",
                    "",
                    "[silver]Perform case-insensitive text grep[/]"
                );
                table.AddRow(
                    "  [cyan]-v[/], [cyan]--invert-match[/]",
                    "",
                    "[silver]Invert filter matching criteria[/]"
                );
                table.AddRow(
                    "  [cyan]-n[/], [cyan]--node[/] [yellow]<nodeId>[/]",
                    "[dim](0xFFFF)[/]",
                    "[silver]Target logical Node ID wildcard[/]"
                );
                table.AddRow(
                    "  [cyan]-w[/], [cyan]--highway[/] [yellow]<id>[/]",
                    "[dim](0xFF)[/]",
                    "[silver]Target execution highway/ring ID wildcard[/]"
                );
                table.AddRow(
                    "  [cyan]-t[/], [cyan]--template[/] [yellow]<id>[/]",
                    "",
                    "[silver]Filter by raw numeric template ID[/]"
                );

                if (commandPath == "tail")
                {
                    table.AddRow(
                        "  [cyan]-c[/], [cyan]--count[/] [yellow]<n>[/]",
                        "",
                        "[silver]Stop streaming after receiving N matching events[/]"
                    );
                    table.AddRow(
                        "      [cyan]--poll-interval[/] [yellow]<ms>[/]",
                        "[dim](5)[/]",
                        "[silver]Backoff delay in milliseconds when idle[/]"
                    );
                }
                else // grep
                {
                    table.AddRow(
                        "  [cyan]-m[/], [cyan]--max-count[/] [yellow]<n>[/]",
                        "[dim](100)[/]",
                        "[silver]Maximum historical matches to return[/]"
                    );
                    table.AddRow(
                        "  [cyan]-c[/], [cyan]--limit[/] [yellow]<n>[/]",
                        "",
                        "[silver]Limit total events processed/scanned[/]"
                    );
                    table.AddRow(
                        "  [cyan]-r[/], [cyan]--reverse[/]",
                        "",
                        "[silver]Print matches in reverse chronological order (newest first)[/]"
                    );
                    table.AddRow(
                        "      [cyan]--since[/] [yellow]<duration>[/]",
                        "",
                        "[silver]Lower bound duration relative to now (e.g. 30s, 5m, 2h, 1d)[/]"
                    );
                    table.AddRow(
                        "      [cyan]--until[/] [yellow]<duration>[/]",
                        "",
                        "[silver]Upper bound duration relative to now (e.g. 10s, 1m)[/]"
                    );
                    table.AddRow(
                        "      [cyan]--from-epoch[/] [yellow]<ns>[/]",
                        "",
                        "[silver]Explicit lower bound timestamp in UTC nanoseconds[/]"
                    );
                    table.AddRow(
                        "      [cyan]--to-epoch[/] [yellow]<ns>[/]",
                        "",
                        "[silver]Explicit upper bound timestamp in UTC nanoseconds[/]"
                    );
                }

                table.AddRow(
                    "      [cyan]--arg0-mask[/] [yellow]<hex>[/]",
                    "",
                    "[silver]64-bit bitmask filter applied to Arg0 register[/]"
                );
                table.AddRow(
                    "      [cyan]--arg0-expected[/] [yellow]<hex>[/]",
                    "",
                    "[silver]Expected bit value after applying --arg0-mask[/]"
                );
                table.AddRow(
                    "      [cyan]--arg1-mask[/] [yellow]<hex>[/]",
                    "",
                    "[silver]64-bit bitmask filter applied to Arg1 register[/]"
                );
                table.AddRow(
                    "      [cyan]--arg1-expected[/] [yellow]<hex>[/]",
                    "",
                    "[silver]Expected bit value after applying --arg1-mask[/]"
                );
                table.AddRow(
                    "      [cyan]--raw[/]",
                    "",
                    "[silver]Render raw low-level register hex dumps instead of decoded text[/]"
                );

                table.AddRow(
                    "  [cyan]-o[/], [cyan]--output[/] [yellow]<format>[/]",
                    "[dim](text)[/]",
                    "[silver]Output format: 'text', 'json', or 'compact'[/]"
                );
                table.AddRow(
                    "      [cyan]--no-color[/]",
                    "",
                    "[silver]Disable ANSI color escape codes[/]"
                );
                AddCommonConfigOptions(table);
                break;
        }
    }

    private static void AddCommonConfigOptions(Table table)
    {
        table.AddRow(
            "      [cyan]--config[/] [yellow]<path>[/]",
            "",
            "[silver]Override path to obs.config.json[/]"
        );
        table.AddRow(
            "      [cyan]--schema[/] [yellow]<path>[/]",
            "",
            "[silver]Override path to telemetry-schema.json[/]"
        );
    }

    private static string FormatExampleToken(string token)
    {
        if (token.StartsWith('-'))
            return $"[cyan]{token}[/]";
        if (token.StartsWith('<') || token.EndsWith('>'))
            return $"[yellow]{token}[/]";
        return $"[white]{token}[/]";
    }
}
