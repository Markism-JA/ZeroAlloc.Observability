using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Observability.Cli.Commands.Common;
using Observability.Cli.Configuration;
using Observability.Cli.Formatting;
using Observability.Core;
using Observability.Core.Events;
using Observability.Reader.Discovery;
using Observability.Reader.Filtering;
using Observability.TelemetryManifest.Schema.Repository;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Grep;

public sealed unsafe class GrepCommand : DataPlaneCommand<GrepSettings>
{
    private const int HistoricalBatchSize = 256;
    private const int MaxEmptyRetries = 8;
    private const int RetryDelayMs = 5;
    private const int EventColumnWidth = 20;

    protected override int Execute(
        CommandContext context,
        GrepSettings settings,
        ObservabilityContext obsContext,
        CancellationToken cancellationToken
    )
    {
        Span<NodeTransition> transitions = stackalloc NodeTransition[obsContext.Session.MaxNodes];
        obsContext.Session.PollTopology(transitions);

        bool runInteractive =
            settings.Interactive
            || (
                string.IsNullOrEmpty(settings.ResolvedPattern)
                && string.IsNullOrEmpty(settings.EventName)
                && !Console.IsOutputRedirected
                && !settings.IsJsonOutput
            );

        if (runInteractive && !Console.IsOutputRedirected)
        {
            return RunInteractiveFzf(settings, obsContext, cancellationToken);
        }

        return RunStandardCliGrep(settings, obsContext, cancellationToken);
    }

    // =========================================================================
    // 1. STANDARD CLI SCRIPTABLE PIPELINE
    // =========================================================================

    private static int RunStandardCliGrep(
        GrepSettings settings,
        ObservabilityContext obsContext,
        CancellationToken cancellationToken
    )
    {
        var tier1 = EventFilterDescriptor.CreateDefault();
        tier1.TargetNodeId = settings.NodeId ?? 0xFFFF;
        tier1.TargetHighwayId = settings.HighwayId ?? 0xFF;

        if (settings.MinLevel != DiagnosticLevel.Trace && settings.MinLevel != DiagnosticLevel.Off)
        {
            tier1.MinLevel = settings.MinLevel;
        }

        if (settings.MaxLevel != DiagnosticLevel.Critical && settings.MaxLevel != default)
        {
            tier1.MaxLevel = settings.MaxLevel;
        }

        if (settings.TemplateId.HasValue)
        {
            tier1.SingleTemplateId = settings.TemplateId.Value;
        }
        else if (!string.IsNullOrEmpty(settings.EventName))
        {
            if (
                obsContext.Schema != null
                && obsContext.Schema.TryGetEventByName(settings.EventName, out var eventDef)
            )
            {
                tier1.SingleTemplateId = eventDef!.TemplateId;
            }
            else
            {
                AnsiConsole.Console.WriteLine(
                    $"\u001b[31mError:\u001b[0m Event '{settings.EventName}' was not found in the loaded schema."
                );
                return 2;
            }
        }

        tier1.InvertMatch = settings.InvertMatch;

        // Compute temporal bounds from --since / --until or explicit epoch nanoseconds
        DurationParser.ComputeTimestampBounds(
            settings.Since,
            settings.Until,
            settings.FromEpochNs,
            settings.ToEpochNs,
            out tier1.MinTimestampNs,
            out tier1.MaxTimestampNs
        );

        if (!string.IsNullOrEmpty(settings.Arg0Mask))
        {
            tier1.Arg0Bitmask = ParseHex(settings.Arg0Mask);
            tier1.Arg0Expected = ParseHex(settings.Arg0Expected);
        }
        if (!string.IsNullOrEmpty(settings.Arg1Mask))
        {
            tier1.Arg1Bitmask = ParseHex(settings.Arg1Mask);
            tier1.Arg1Expected = ParseHex(settings.Arg1Expected);
        }

        string pattern = settings.ResolvedPattern ?? string.Empty;
        EventSemanticGrepDescriptor tier2 = string.IsNullOrEmpty(pattern)
            ? default
            : new EventSemanticGrepDescriptor(
                pattern.AsSpan(),
                settings.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal,
                settings.InvertMatch
            );

        delegate* <uint, ulong, ulong, char*, int, int> formatterPtr =
            &DefaultEventFormatter.Format;

        Span<EventEnvelope> batch = stackalloc EventEnvelope[Math.Min(settings.MaxCount, HistoricalBatchSize)];
        var matchedResults = new List<EventEnvelope>(Math.Min(settings.MaxCount, 1024));

        long queryStartTicks = Stopwatch.GetTimestamp();

        // Historical query: scans backward chronologically across circular rings (T_new -> T_old)
        int read = settings.NodeId.HasValue
            ? obsContext.Session.QueryNodeHistory(
                settings.NodeId.Value,
                batch,
                in tier1,
                in tier2,
                formatterPtr
            )
            : obsContext.Session.QueryClusterHistory(
                batch,
                in tier1,
                in tier2,
                formatterPtr
            );

        for (int i = 0; i < read && matchedResults.Count < settings.MaxCount; i++)
        {
            matchedResults.Add(batch[i]);
        }

        double elapsedMs =
            (Stopwatch.GetTimestamp() - queryStartTicks) * 1000.0 / Stopwatch.Frequency;

        if (settings.Reverse)
        {
            matchedResults.Reverse();
        }

        bool isPipedOrJson = Console.IsOutputRedirected || settings.IsJsonOutput;
        bool useColors = !settings.NoColor && !Console.IsOutputRedirected && !isPipedOrJson;

        foreach (var env in matchedResults)
        {
            if (settings.IsJsonOutput)
            {
                RenderJson(in env, obsContext.Schema);
            }
            else if (string.Equals(settings.Output, "raw", StringComparison.OrdinalIgnoreCase))
            {
                RenderRaw(in env);
            }
            else if (string.Equals(settings.Output, "compact", StringComparison.OrdinalIgnoreCase))
            {
                RenderCompact(in env, obsContext.Schema, useColors);
            }
            else
            {
                RenderText(in env, obsContext.Schema, useColors);
            }
        }

        if (!isPipedOrJson)
        {
            AnsiConsole.Console.WriteLine(
                $"\u001b[90mMatched {matchedResults.Count} event(s) in {elapsedMs:F2}ms.\u001b[0m"
            );
        }

        return 0;
    }

    // =========================================================================
    // 2. INTERACTIVE FZF FUZZY FINDER
    // =========================================================================

    private static int RunInteractiveFzf(
        GrepSettings settings,
        ObservabilityContext obsContext,
        CancellationToken cancellationToken
    )
    {
        var rawEvents = new List<EventEnvelope>(2048);
        var tier1 = EventFilterDescriptor.CreateDefault();
        tier1.TargetNodeId = settings.NodeId ?? 0xFFFF;
        tier1.TargetHighwayId = settings.HighwayId ?? 0xFF;

        delegate* <uint, ulong, ulong, char*, int, int> formatterPtr =
            &DefaultEventFormatter.Format;

        // Allocated on the heap so it can be safely captured inside the Spectre.Console live loop closure
        var batch = new EventEnvelope[HistoricalBatchSize];

        // 1. Initial historical snapshot
        int read = settings.NodeId.HasValue
            ? obsContext.Session.QueryNodeHistory(settings.NodeId.Value, batch.AsSpan(), in tier1, default, formatterPtr)
            : obsContext.Session.QueryClusterHistory(batch.AsSpan(), in tier1, default, formatterPtr);

        for (int i = 0; i < read; i++)
            rawEvents.Add(batch[i]);

        if (settings.Reverse)
        {
            rawEvents.Reverse();
        }

        // Build completion pool from schema and cluster nodes
        var completionDictionary = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CRIT",
            "ERROR",
            "WARN",
            "INFO",
            "DEBUG",
            "TRACE",
            "node:",
            "hwy:",
        };

        foreach (var evt in obsContext.GetAllEvents())
        {
            if (!string.IsNullOrEmpty(evt.MethodName))
                completionDictionary.Add(evt.MethodName);
        }

        Span<ushort> activeNodesScratch = stackalloc ushort[obsContext.Session.MaxNodes];
        int activeNodeCount = obsContext.Session.GetActiveNodeIds(activeNodesScratch);
        for (int i = 0; i < activeNodeCount; i++)
        {
            completionDictionary.Add($"node:{activeNodesScratch[i]}");
        }

        string query = settings.ResolvedPattern ?? string.Empty;
        int selectedIndex = 0;
        int completionIndex = 0;
        List<string> activeCompletions = new();

        int exitCode = 0;

        AnsiConsole.AlternateScreen(() =>
        {
            AnsiConsole.Cursor.Hide();

            try
            {
                bool showPreview = Console.WindowHeight >= 15;
                var layout = new Layout("Root");

                if (showPreview)
                {
                    layout.SplitRows(
                        new Layout("SearchPrompt") { Size = 3 },
                        new Layout("ResultsList") { Ratio = 1 },
                        new Layout("PreviewPane") { Size = 6 }
                    );
                }
                else
                {
                    layout.SplitRows(
                        new Layout("SearchPrompt") { Size = 3 },
                        new Layout("ResultsList") { Ratio = 1 }
                    );
                }

                AnsiConsole
                    .Live(layout)
                    .AutoClear(true)
                    .Start(liveCtx =>
                    {
                        while (!cancellationToken.IsCancellationRequested)
                        {
                            // 2. Continuous background ingestion from shared memory
                            int incoming = obsContext.Session.ReadMergedEvents(
                                batch.AsSpan(),
                                in tier1,
                                default,
                                formatterPtr,
                                out _
                            );
                            if (incoming > 0)
                            {
                                for (int i = 0; i < incoming && rawEvents.Count < 8192; i++)
                                {
                                    rawEvents.Add(batch[i]);
                                }
                            }

                            var filtered = FilterEvents(rawEvents, query, obsContext.Schema);
                            selectedIndex = Math.Clamp(
                                selectedIndex,
                                0,
                                Math.Max(0, filtered.Count - 1)
                            );

                            activeCompletions = ResolveCompletions(query, completionDictionary);
                            string ghostCompletion = GetGhostSuffix(
                                query,
                                activeCompletions,
                                completionIndex
                            );

                            layout["SearchPrompt"]
                                .Update(
                                    BuildSearchHeader(
                                        query,
                                        ghostCompletion,
                                        activeCompletions,
                                        filtered.Count,
                                        rawEvents.Count
                                    )
                                );

                            int displayHeight = showPreview
                                ? Math.Max(3, Console.WindowHeight - 12)
                                : Math.Max(3, Console.WindowHeight - 5);

                            layout["ResultsList"]
                                .Update(
                                    BuildResultsPanel(
                                        filtered,
                                        selectedIndex,
                                        displayHeight,
                                        obsContext.Schema
                                    )
                                );

                            if (showPreview)
                            {
                                EventEnvelope? selectedEnv =
                                    (filtered.Count > 0 && selectedIndex < filtered.Count)
                                        ? filtered[selectedIndex]
                                        : null;
                                layout["PreviewPane"]
                                    .Update(BuildPreviewPanel(selectedEnv, obsContext.Schema));
                            }

                            liveCtx.Refresh();

                            if (Console.KeyAvailable)
                            {
                                var key = Console.ReadKey(intercept: true);

                                if (
                                    key.Key is ConsoleKey.Escape
                                    || (
                                        key.Modifiers.HasFlag(ConsoleModifiers.Control)
                                        && key.Key is ConsoleKey.C
                                    )
                                )
                                {
                                    exitCode = 0;
                                    break;
                                }

                                if (key.Key is ConsoleKey.Enter)
                                {
                                    exitCode = 0;
                                    break;
                                }

                                if (key.Key is ConsoleKey.Tab)
                                {
                                    if (activeCompletions.Count > 0)
                                    {
                                        completionIndex =
                                            (completionIndex + 1) % activeCompletions.Count;
                                        query = ApplyCompletion(
                                            query,
                                            activeCompletions[completionIndex]
                                        );
                                    }
                                    continue;
                                }

                                switch (key.Key)
                                {
                                    case ConsoleKey.DownArrow
                                    or ConsoleKey.J
                                        when key.Modifiers.HasFlag(ConsoleModifiers.Control)
                                            || key.Key == ConsoleKey.DownArrow:
                                        selectedIndex++;
                                        break;

                                    case ConsoleKey.UpArrow
                                    or ConsoleKey.K
                                        when key.Modifiers.HasFlag(ConsoleModifiers.Control)
                                            || key.Key == ConsoleKey.UpArrow:
                                        selectedIndex = Math.Max(0, selectedIndex - 1);
                                        break;

                                    case ConsoleKey.PageDown:
                                        selectedIndex += 10;
                                        break;

                                    case ConsoleKey.PageUp:
                                        selectedIndex = Math.Max(0, selectedIndex - 10);
                                        break;

                                    case ConsoleKey.Backspace:
                                        if (query.Length > 0)
                                        {
                                            query = query[..^1];
                                            completionIndex = 0;
                                        }
                                        break;

                                    default:
                                        if (!char.IsControl(key.KeyChar))
                                        {
                                            query += key.KeyChar;
                                            completionIndex = 0;
                                        }
                                        break;
                                }
                            }
                            else
                            {
                                Thread.Sleep(16);
                            }
                        }
                    });
            }
            finally
            {
                AnsiConsole.Cursor.Show();
            }
        });

        return exitCode;
    }

    // =========================================================================
    // 3. AUTOCOMPLETIONS & FILTERING
    // =========================================================================

    private static List<EventEnvelope> FilterEvents(
        List<EventEnvelope> events,
        string query,
        SchemaRepository? schema
    )
    {
        if (string.IsNullOrWhiteSpace(query))
            return events;

        var tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var matches = new List<EventEnvelope>(events.Count);

        foreach (var env in events)
        {
            string eventName =
                (schema != null && schema.TryGetEvent(env.TemplateId, out var def) && def != null)
                    ? def.MethodName ?? $"TID:{env.TemplateId}"
                    : $"TID:{env.TemplateId}";

            string levelName = ((DiagnosticLevel)env.Level).ToString();
            string msg =
                (schema != null)
                    ? schema.FormatEvent(env.TemplateId, env.Arg0, env.Arg1) ?? string.Empty
                    : string.Empty;

            bool allMatched = true;

            foreach (var token in tokens)
            {
                if (
                    token.StartsWith("node:", StringComparison.OrdinalIgnoreCase)
                    && ushort.TryParse(token.AsSpan(5), out ushort targetNode)
                )
                {
                    if (env.NodeId != targetNode)
                    {
                        allMatched = false;
                        break;
                    }
                    continue;
                }

                if (
                    token.StartsWith("hwy:", StringComparison.OrdinalIgnoreCase)
                    && byte.TryParse(token.AsSpan(4), out byte targetHwy)
                )
                {
                    if (env.HighwayId != targetHwy)
                    {
                        allMatched = false;
                        break;
                    }
                    continue;
                }

                bool matchToken =
                    eventName.Contains(token, StringComparison.OrdinalIgnoreCase)
                    || levelName.Contains(token, StringComparison.OrdinalIgnoreCase)
                    || msg.Contains(token, StringComparison.OrdinalIgnoreCase)
                    || env.Arg0.ToString("X").Contains(token, StringComparison.OrdinalIgnoreCase)
                    || env.Arg1.ToString("X").Contains(token, StringComparison.OrdinalIgnoreCase);

                if (!matchToken)
                {
                    allMatched = false;
                    break;
                }
            }

            if (allMatched)
            {
                matches.Add(env);
            }
        }

        return matches;
    }

    private static List<string> ResolveCompletions(string query, HashSet<string> dictionary)
    {
        if (string.IsNullOrWhiteSpace(query))
            return new List<string>();

        string lastToken =
            query.Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? string.Empty;
        if (lastToken.Length < 1)
            return new List<string>();

        return dictionary
            .Where(w =>
                w.StartsWith(lastToken, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(w, lastToken, StringComparison.OrdinalIgnoreCase)
            )
            .OrderBy(w => w.Length)
            .Take(5)
            .ToList();
    }

    private static string GetGhostSuffix(
        string query,
        List<string> completions,
        int completionIndex
    )
    {
        if (completions.Count == 0)
            return string.Empty;
        string target = completions[Math.Clamp(completionIndex, 0, completions.Count - 1)];

        string lastToken =
            query.Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? string.Empty;
        if (target.Length > lastToken.Length)
        {
            return target[lastToken.Length..];
        }

        return string.Empty;
    }

    private static string ApplyCompletion(string query, string candidate)
    {
        int lastSpace = query.LastIndexOf(' ');
        if (lastSpace < 0)
        {
            return candidate + " ";
        }

        return query[..(lastSpace + 1)] + candidate + " ";
    }

    // =========================================================================
    // 4. PANELS & MARKUP RENDERING
    // =========================================================================

    private static Panel BuildSearchHeader(
        string query,
        string ghostSuffix,
        List<string> completions,
        int matchedCount,
        int totalCount
    )
    {
        var grid = new Grid().Expand();
        grid.AddColumn(new GridColumn());

        string ghostMarkup = !string.IsNullOrEmpty(ghostSuffix)
            ? $"[dim]{Markup.Escape(ghostSuffix)}[/]"
            : string.Empty;
        grid.AddRow(
            $"[bold aqua]QUERY >[/] [bold white]{Markup.Escape(query)}[/]{ghostMarkup}[blink]_[/]"
        );

        string completionPills =
            completions.Count > 0
                ? "  [dim]Tab suggestions:[/] "
                    + string.Join(
                        " ",
                        completions.Select(c => $"[bold black on cyan]{Markup.Escape(c)}[/]")
                    )
                : string.Empty;

        grid.AddRow(
            $"[silver]{matchedCount}[/][dim]/{totalCount} matches[/]  •  [dim][[Tab]][/] Complete  •  [dim][[↑/↓]][/] Navigate  •  [dim][[Enter/Esc]][/] Exit{completionPills}"
        );

        return new Panel(grid)
        {
            Border = BoxBorder.Rounded,
            BorderStyle = new Style(Color.Aqua),
            Padding = new Padding(1, 0, 1, 0),
            Expand = true,
        };
    }

    private static Panel BuildResultsPanel(
        List<EventEnvelope> matches,
        int selectedIndex,
        int displayHeight,
        SchemaRepository? schema
    )
    {
        var table = new Table().Border(TableBorder.None).HideHeaders().Expand();
        table.AddColumn(new TableColumn("Content"));

        if (matches.Count == 0)
        {
            table.AddRow("[dim]No matching diagnostic frames found in memory window.[/]");
        }
        else
        {
            int start = Math.Max(0, selectedIndex - (displayHeight / 2));
            int end = Math.Min(matches.Count, start + displayHeight);

            for (int i = start; i < end; i++)
            {
                var env = matches[i];
                bool isSelected = i == selectedIndex;
                string cursor = isSelected ? "[bold yellow]>[/] " : "  ";

                string formattedLine = FormatEventLine(in env, schema);
                table.AddRow($"{cursor}{formattedLine}");
            }
        }

        return new Panel(table)
        {
            Header = new PanelHeader("[bold aqua]Historical Event Log (EVNT)[/]"),
            Border = BoxBorder.Rounded,
            Padding = new Padding(1, 0, 1, 0),
            Expand = true,
        };
    }

    private static Panel BuildPreviewPanel(EventEnvelope? env, SchemaRepository? schema)
    {
        if (!env.HasValue)
        {
            return new Panel(new Text("No event selected."))
            {
                Header = new PanelHeader("[dim]Decoded Inspection[/]"),
                Border = BoxBorder.Rounded,
            };
        }

        var e = env.Value;
        var grid = new Grid().Expand();
        grid.AddColumn(new GridColumn().PadRight(4));
        grid.AddColumn(new GridColumn());

        string eventName =
            (schema != null && schema.TryGetEvent(e.TemplateId, out var def) && def != null)
                ? def.MethodName ?? $"TID:{e.TemplateId}"
                : $"TID:{e.TemplateId}";

        grid.AddRow(
            "[silver]Event Template:[/]",
            $"[bold aqua]{Markup.Escape(eventName)}[/] [dim](ID: 0x{e.TemplateId:X4})[/]"
        );
        grid.AddRow(
            "[silver]Origin Identity:[/]",
            $"[cyan]N{e.NodeId:D2}[/]:[yellow]H{e.HighwayId:D2}[/]  •  Level: {GetLevelMarkup((DiagnosticLevel)e.Level)}"
        );
        grid.AddRow(
            "[silver]Raw Arguments:[/]",
            $"Arg0: [white]0x{e.Arg0:X16}[/]  Arg1: [white]0x{e.Arg1:X16}[/]"
        );

        if (
            schema != null
            && schema.TryUnpackEventFields(e.TemplateId, e.Arg0, e.Arg1, out var fields)
            && fields != null
        )
        {
            string unpackedStr = string.Join(
                "  ",
                fields.Select(f =>
                    $"[silver]{Markup.Escape(f.Key)}:[/] [cyan]{Markup.Escape(f.Value?.ToString() ?? string.Empty)}[/]"
                )
            );
            grid.AddRow("[silver]Decoded Fields:[/]", unpackedStr);
        }

        return new Panel(grid)
        {
            Header = new PanelHeader($"[bold yellow]● Frame Inspection — TID:{e.TemplateId}[/]"),
            Border = BoxBorder.Rounded,
            BorderStyle = new Style(Color.Yellow),
            Padding = new Padding(1, 0, 1, 0),
            Expand = true,
        };
    }

    private static string FormatEventLine(in EventEnvelope env, SchemaRepository? schema)
    {
        string ts = FormatTimestamp(env.TimestampNs);
        string levelMarkup = GetLevelMarkup((DiagnosticLevel)env.Level);

        string eventName;
        string message;

        if (schema != null && schema.TryGetEvent(env.TemplateId, out var evtDef) && evtDef != null)
        {
            eventName = evtDef.MethodName ?? $"TID:{env.TemplateId}";
            message =
                schema.FormatEvent(env.TemplateId, env.Arg0, env.Arg1)
                ?? $"0x{env.Arg0:X16} 0x{env.Arg1:X16}";
        }
        else
        {
            eventName = $"TID:{env.TemplateId:D5}";
            message = $"0x{env.Arg0:X16} 0x{env.Arg1:X16}";
        }

        if (eventName.Length > EventColumnWidth)
        {
            eventName = string.Concat(eventName.AsSpan(0, EventColumnWidth - 3), "...");
        }

        return $"[dim]{ts}[/]  [cyan]N{env.NodeId:D2}[/]:[yellow]H{env.HighwayId:D2}[/]  {levelMarkup}  [bold white][[{Markup.Escape(eventName), -20}]][/]  {Markup.Escape(message)}";
    }

    // =========================================================================
    // 5. STDOUT / PIPE OUTPUT ENGINES
    // =========================================================================

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void RenderText(in EventEnvelope env, SchemaRepository? schema, bool useColors)
    {
        string ts = FormatTimestamp(env.TimestampNs);
        var (levelTag, color) = GetLevelDisplay((DiagnosticLevel)env.Level);

        string eventName;
        string message;

        if (schema != null && schema.TryGetEvent(env.TemplateId, out var evtDef) && evtDef != null)
        {
            eventName = evtDef.MethodName ?? $"TID:{env.TemplateId}";
            message =
                schema.FormatEvent(env.TemplateId, env.Arg0, env.Arg1)
                ?? $"0x{env.Arg0:X16} 0x{env.Arg1:X16}";
        }
        else
        {
            eventName = $"TID:{env.TemplateId:D5}";
            message = $"0x{env.Arg0:X16} 0x{env.Arg1:X16}";
        }

        if (eventName.Length > EventColumnWidth)
        {
            eventName = string.Concat(eventName.AsSpan(0, EventColumnWidth - 3), "...");
        }

        if (useColors)
        {
            Console.WriteLine(
                $"\u001b[90m{ts}\u001b[0m  \u001b[36mN{env.NodeId:D2}\u001b[0m:\u001b[33mH{env.HighwayId:D2}\u001b[0m  {color}[{levelTag}]\u001b[0m  \u001b[1;37m[{eventName, -20}]\u001b[0m  {message}"
            );
        }
        else
        {
            Console.WriteLine(
                $"{ts}  N{env.NodeId:D2}:H{env.HighwayId:D2}  [{levelTag}]  [{eventName, -20}]  {message}"
            );
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void RenderCompact(
        in EventEnvelope env,
        SchemaRepository? schema,
        bool useColors
    )
    {
        string levelChar = ((DiagnosticLevel)env.Level).ToString()[..1].ToUpperInvariant();
        var (_, color) = GetLevelDisplay((DiagnosticLevel)env.Level);

        string name =
            (schema != null && schema.TryGetEvent(env.TemplateId, out var evtDef) && evtDef != null)
                ? evtDef.MethodName ?? env.TemplateId.ToString()
                : env.TemplateId.ToString();

        if (name.Length > EventColumnWidth)
        {
            name = string.Concat(name.AsSpan(0, EventColumnWidth - 3), "...");
        }

        if (useColors)
        {
            Console.WriteLine(
                $"{env.TimestampNs, -19}  \u001b[36mN{env.NodeId:D2}\u001b[0m:\u001b[33mH{env.HighwayId:D2}\u001b[0m  {color}{levelChar}\u001b[0m  \u001b[1;37m{name, -20}\u001b[0m  0x{env.Arg0:X16} 0x{env.Arg1:X16}"
            );
        }
        else
        {
            Console.WriteLine(
                $"{env.TimestampNs, -19}  N{env.NodeId:D2}:H{env.HighwayId:D2}  {levelChar}  {name, -20}  0x{env.Arg0:X16} 0x{env.Arg1:X16}"
            );
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void RenderJson(in EventEnvelope env, SchemaRepository? schema)
    {
        string? eventName = null;
        Dictionary<string, object>? fields = null;

        if (schema != null && schema.TryGetEvent(env.TemplateId, out var evtDef))
        {
            eventName = evtDef?.MethodName;
            schema.TryUnpackEventFields(env.TemplateId, env.Arg0, env.Arg1, out fields);
        }

        var record = new
        {
            timestampNs = env.TimestampNs,
            nodeId = env.NodeId,
            highwayId = env.HighwayId,
            level = ((DiagnosticLevel)env.Level).ToString(),
            templateId = env.TemplateId,
            @event = eventName,
            fields,
            arg0 = env.Arg0,
            arg1 = env.Arg1,
        };

        AnsiConsole.WriteLine(JsonSerializer.Serialize(record));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string FormatTimestamp(long timestampNs)
    {
        if (timestampNs <= 0)
            return "0000-00-00T00:00:00.000000Z";

        long unixTicks = timestampNs / 100;
        long totalTicks =
            unixTicks > 500_000_000_000_000_000L ? unixTicks : DateTime.UnixEpoch.Ticks + unixTicks;

        if (
            totalTicks < DateTimeOffset.MinValue.Ticks
            || totalTicks > DateTimeOffset.MaxValue.Ticks
        )
            return $"{timestampNs, -27}";

        var dto = new DateTimeOffset(totalTicks, TimeSpan.Zero);
        return dto.ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ");
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (string Label, string AnsiColor) GetLevelDisplay(DiagnosticLevel level) =>
        level switch
        {
            DiagnosticLevel.Critical => ("CRIT ", "\u001b[1;35m"),
            DiagnosticLevel.Error => ("ERROR", "\u001b[1;31m"),
            DiagnosticLevel.Warning => ("WARN ", "\u001b[1;33m"),
            DiagnosticLevel.Info => ("INFO ", "\u001b[32m"),
            DiagnosticLevel.Debug => ("DEBUG", "\u001b[34m"),
            DiagnosticLevel.Trace => ("TRACE", "\u001b[90m"),
            _ => ("UNKN ", "\u001b[0m"),
        };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string GetLevelMarkup(DiagnosticLevel level) =>
        level switch
        {
            DiagnosticLevel.Critical => "[bold magenta][[CRIT ]][/]",
            DiagnosticLevel.Error => "[bold red][[ERROR]][/]",
            DiagnosticLevel.Warning => "[bold yellow][[WARN ]][/]",
            DiagnosticLevel.Info => "[green][[INFO ]][/]",
            DiagnosticLevel.Debug => "[blue][[DEBUG]][/]",
            DiagnosticLevel.Trace => "[dim][[TRACE]][/]",
            _ => "[dim][[UNKN ]][/]",
        };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void RenderRaw(in EventEnvelope env)
    {
        Console.WriteLine(
            $"{env.TimestampNs} {env.NodeId} {env.HighwayId} {env.Level} {env.TemplateId} 0x{env.Arg0:X16} 0x{env.Arg1:X16}"
        );
    }

    private static ulong ParseHex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return 0;
        string clean = hex.Trim();
        if (clean.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            clean = clean[2..];
        return ulong.TryParse(clean, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out ulong val) ? val : 0;
    }
}
