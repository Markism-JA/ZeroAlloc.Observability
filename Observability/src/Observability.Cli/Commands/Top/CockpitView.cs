using System.Diagnostics;
using Observability.Cli.Commands.Common;
using Observability.Core;
using Observability.Core.Egress;
using Observability.Core.Events;
using Observability.Core.Metrics;
using Observability.Reader.Engine;
using Observability.TelemetryManifest.Schema.Repository;
using Spectre.Console;

namespace Observability.Cli.Commands.Top;

public static unsafe class CockpitView
{
    private static readonly Style FocusedBorderStyle = new(
        Color.Yellow,
        decoration: Decoration.Bold
    );
    private static readonly Style UnfocusedBorderStyle = new(Color.Grey37);

    public static Layout CreateRootLayout()
    {
        return new Layout("Root").SplitRows(
            new Layout("Header") { Size = 4 },
            new Layout("TopPanels").SplitColumns(
                new Layout("Transport") { Ratio = 1 },
                new Layout("Senders") { Ratio = 1 }
            ),
            new Layout("BottomPanels").SplitColumns(
                new Layout("Metrics") { Ratio = 3 },
                new Layout("Events") { Ratio = 2 }
            )
        );
    }

    public static Panel BuildHeader(
        ObservabilityContext obsContext,
        CockpitState state,
        int activeNodes
    )
    {
        string schemaName =
            obsContext.Schema != null
                ? $"{obsContext.Schema.EventsCount} events, {obsContext.Schema.MetricsCount} metrics"
                : "raw binary catalog";

        string scope = !string.IsNullOrEmpty(obsContext.Config.AppScope)
            ? obsContext.Config.AppScope
            : "default";

        string pauseBadge = state.IsPaused ? " [bold black on yellow] FROZEN [/]" : string.Empty;
        string droppedBadge =
            state.TotalDroppedFrames > 0
                ? $" [bold white on red] DROPPED {state.TotalDroppedFrames:N0} [/]"
                : string.Empty;
        string filterBadge = state.IsolatedNodeId.HasValue
            ? $" [bold black on cyan] ISOLATED: NODE {state.IsolatedNodeId.Value:D2} [/]"
            : string.Empty;

        string navHints = state.FocusedPanel switch
        {
            CockpitPanel.Transport =>
                "[dim][[Tab/1-4]][/] Focus  •  [dim][[↑/↓]][/] Select Transport  •  [dim][[Enter]][/] Isolate  •  [dim][[x]][/] Prune Dead",
            CockpitPanel.Senders =>
                "[dim][[Tab/1-4]][/] Focus  •  [dim][[↑/↓]][/] Select Sender  •  [dim][[Enter]][/] Isolate Node  •  [dim][[x]][/] Prune Dead",
            CockpitPanel.Metrics =>
                "[dim][[Tab/1-4]][/] Focus  •  [dim][[↑/↓]][/] Select Row  •  [dim][[←/→]][/] Page  •  [dim][[Enter]][/] Inspect Modal",
            CockpitPanel.Events =>
                "[dim][[Tab/1-4]][/] Focus  •  [dim][[↑/↓]][/] Scroll History  •  [dim][[End]][/] Snap to Live",
            _ => "[dim][[q]][/] quit  •  [dim][[p]][/] freeze  •  [dim][[x]][/] prune dead",
        };

        var grid = new Grid().Expand();
        grid.AddColumn(new GridColumn().LeftAligned());
        grid.AddColumn(new GridColumn().RightAligned());

        grid.AddRow(
            $"[bold aqua]OBSERVABILITY CLUSTER COCKPIT[/] [dim]({Markup.Escape(scope)})[/]{pauseBadge}{droppedBadge}{filterBadge}",
            $"[dim]ROUTING NODES[/] [bold green]{activeNodes}[/]"
        );

        grid.AddRow(
            $"[silver]PREFIX[/] [cyan]{Markup.Escape(obsContext.Config.SegmentPrefix)}[/]  [dim]•[/]  [silver]SCHEMA[/] [dim]{Markup.Escape(schemaName)}[/]",
            navHints
        );

        return new Panel(grid)
        {
            Border = BoxBorder.Square,
            Padding = new Padding(1, 0, 1, 0),
            Expand = true,
        };
    }

    public static Panel BuildTransportPanel(
        ObservabilityContext obsContext,
        CockpitState state,
        ReadOnlySpan<ushort> nodes
    )
    {
        bool isFocused = state.FocusedPanel == CockpitPanel.Transport;
        var table = new Table().Border(TableBorder.None).Expand();
        table.AddColumn(new TableColumn("[bold]NODE[/]").Centered());
        table.AddColumn(new TableColumn("[bold]STATUS[/]").Centered());
        table.AddColumn(new TableColumn("[bold]FILL[/]").RightAligned());
        table.AddColumn(new TableColumn("[bold]DRAINED[/]").RightAligned());
        table.AddColumn(new TableColumn("[bold]ERRORS[/]").RightAligned());

        bool found = false;

        for (int i = 0; i < nodes.Length; i++)
        {
            ushort nodeId = nodes[i];
            if (obsContext.Session.TrySampleDaemonMetrics(nodeId, out EgressDaemonMetrics m))
            {
                found = true;
                double fillPercent = m.MaxRingFillBps / 100.0;
                string statusMarkup =
                    m.DriverErrorsTotal > 0 ? "[bold red]✖ FAULT[/]"
                    : fillPercent >= 85.0 ? "[bold yellow]▲ SATURATED[/]"
                    : "[bold green]● RUNNING[/]";

                string fillMarkup =
                    fillPercent >= 80.0 ? $"[bold red]{fillPercent:F1}%[/]"
                    : fillPercent >= 50.0 ? $"[yellow]{fillPercent:F1}%[/]"
                    : $"[green]{fillPercent:F1}%[/]";

                string errMarkup =
                    m.DriverErrorsTotal > 0
                        ? $"[bold red]{m.DriverErrorsTotal:N0}[/]"
                        : "[dim]0[/]";

                bool isSelected = isFocused && state.SelectedTransportIndex == i;
                string cursor = isSelected ? "[bold yellow]>[/] " : "  ";

                table.AddRow(
                    $"{cursor}[cyan]N{nodeId:D2}[/]",
                    statusMarkup,
                    fillMarkup,
                    $"{m.TotalBatchesDrained:N0}",
                    errMarkup
                );
            }
        }

        if (!found)
        {
            table.AddRow("[dim]-[/]", "[dim]OFFLINE[/]", "[dim]-[/]", "[dim]-[/]", "[dim]-[/]");
        }

        return new Panel(table)
        {
            Header = new PanelHeader(
                isFocused
                    ? "[bold yellow]● Egress Transport (DAEM)[/]"
                    : "[bold aqua]Egress Transport (DAEM)[/]"
            ),
            Border = isFocused ? BoxBorder.Heavy : BoxBorder.Rounded,
            BorderStyle = isFocused ? FocusedBorderStyle : UnfocusedBorderStyle,
            Padding = new Padding(1, 0, 1, 0),
            Expand = true,
        };
    }

    public static Panel BuildSenderFleetPanel(CockpitState state)
    {
        bool isFocused = state.FocusedPanel == CockpitPanel.Senders;
        var table = new Table().Border(TableBorder.None).Expand();
        table.AddColumn(new TableColumn("[bold]SENDER[/]").Centered());
        table.AddColumn(new TableColumn("[bold]HEALTH[/]").Centered());
        table.AddColumn(new TableColumn("[bold]PULSE RATE[/]").RightAligned());
        table.AddColumn(new TableColumn("[bold]LAST SEEN[/]").RightAligned());

        var senders = state
            .Liveness.Senders.Where(s =>
                !state.IsolatedNodeId.HasValue || s.Key.NodeId == state.IsolatedNodeId.Value
            )
            .OrderBy(s => s.Key.NodeId)
            .ThenBy(s => s.Key.HighwayId)
            .ToList();

        if (senders.Count == 0)
        {
            table.AddRow("[dim]—[/]", "[dim]NO PRODUCERS[/]", "[dim]0 Hz[/]", "[dim]Never[/]");
        }
        else
        {
            long now = Stopwatch.GetTimestamp();
            state.SelectedSenderIndex = Math.Clamp(state.SelectedSenderIndex, 0, senders.Count - 1);

            for (int i = 0; i < senders.Count; i++)
            {
                var s = senders[i];
                double elapsedSec = (double)(now - s.LastSeenLocalTicks) / Stopwatch.Frequency;
                string ageStr =
                    elapsedSec < 1.0 ? $"{elapsedSec * 1000:F0}ms ago" : $"{elapsedSec:F1}s ago";

                string healthMarkup = s.State switch
                {
                    SenderHealthState.Active => "[bold green]● ACTIVE[/]",
                    SenderHealthState.Stale => "[bold yellow]▲ STALE[/]",
                    SenderHealthState.Dead => "[bold red]✖ DEAD[/]",
                    SenderHealthState.Disconnected => "[dim]○ DETACHED[/]",
                    _ => "[dim]UNKNOWN[/]",
                };

                string rateMarkup =
                    s.FrequencyHz > 0 ? $"[cyan]{s.FrequencyHz:F1} Hz[/]" : "[dim]0.0 Hz[/]";

                bool isSelected = isFocused && state.SelectedSenderIndex == i;
                string cursor = isSelected ? "[bold yellow]>[/] " : "  ";

                table.AddRow(
                    $"{cursor}[white]{s.Key}[/]",
                    healthMarkup,
                    rateMarkup,
                    $"[dim]{ageStr}[/]"
                );
            }
        }

        return new Panel(table)
        {
            Header = new PanelHeader(
                isFocused
                    ? "[bold yellow]● Workload Senders (FLEET)[/]"
                    : "[bold aqua]Workload Senders (FLEET)[/]"
            ),
            Border = isFocused ? BoxBorder.Heavy : BoxBorder.Rounded,
            BorderStyle = isFocused ? FocusedBorderStyle : UnfocusedBorderStyle,
            Padding = new Padding(1, 0, 1, 0),
            Expand = true,
        };
    }

    public static Panel BuildMetricsPanel(
        CockpitState state,
        SchemaRepository? schema,
        int pageSize
    )
    {
        bool isFocused = state.FocusedPanel == CockpitPanel.Metrics;
        var table = new Table().Border(TableBorder.None).Expand();
        table.AddColumn(new TableColumn("[bold]METRIC[/]"));
        table.AddColumn(new TableColumn("[bold]SENDER[/]").Centered());
        table.AddColumn(new TableColumn("[bold]SIZE[/]").RightAligned());
        table.AddColumn(new TableColumn("[bold]VITALS / TELEMETRY FIELDS[/]"));

        var list = state
            .MetricSlots.Values.Where(m =>
                !state.IsolatedNodeId.HasValue || m.Record.NodeId == state.IsolatedNodeId.Value
            )
            .OrderBy(m => m.Record.NodeId)
            .ThenBy(m => m.Record.MetricTypeId)
            .ToList();

        if (list.Count == 0)
        {
            table.AddRow(
                "[dim]IDLE[/]",
                "[dim]—[/]",
                "[dim]—[/]",
                "[dim]Waiting for live metric mutations...[/]"
            );
            return CreateMetricsPanelContainer(table, isFocused, 0, 0, 0);
        }

        int totalItems = list.Count;
        int totalPages = Math.Max(1, (int)Math.Ceiling(totalItems / (double)pageSize));
        state.MetricPageIndex = Math.Clamp(state.MetricPageIndex, 0, totalPages - 1);

        int start = state.MetricPageIndex * pageSize;
        int sliceCount = Math.Min(pageSize, totalItems - start);
        state.SelectedMetricIndex = Math.Clamp(
            state.SelectedMetricIndex,
            0,
            Math.Max(0, sliceCount - 1)
        );

        long now = Stopwatch.GetTimestamp();

        for (int i = 0; i < sliceCount; i++)
        {
            var slot = list[start + i];
            var rec = slot.Record;
            byte highwayId = rec.Frame.HighwayId;

            // Resolve Sender Liveness
            var senderHealth = state.Liveness.GetSenderState(rec.NodeId, highwayId);
            double secSinceSlotAdvance =
                (double)(now - slot.LastAdvancementTicks) / Stopwatch.Frequency;

            bool isSlotDead =
                senderHealth is SenderHealthState.Dead or SenderHealthState.Disconnected
                || secSinceSlotAdvance >= 5.0;
            bool isSlotStale =
                !isSlotDead
                && (senderHealth == SenderHealthState.Stale || secSinceSlotAdvance >= 1.5);

            string structName = $"0x{rec.MetricTypeId:X4}";
            string payloadStr = "";

            MetricSnapshotFrame frame = rec.Frame;
            var payloadSpan = new ReadOnlySpan<byte>(&frame.Payload[0], 64);

            if (schema != null && schema.TryGetMetric(rec.MetricTypeId, out var def) && def != null)
            {
                structName = def.StructName ?? structName;
                try
                {
                    if (
                        schema.TryUnpackMetricFields(rec.MetricTypeId, payloadSpan, out var fields)
                        && fields != null
                    )
                    {
                        payloadStr = string.Join(
                            "  ",
                            fields
                                .Take(4)
                                .Select(f =>
                                    isSlotDead
                                        ? $"[dim]{Markup.Escape(f.Key)}:[/] [dim strike]{Markup.Escape(f.Value?.ToString() ?? string.Empty)}[/]"
                                        : $"[silver]{Markup.Escape(f.Key)}:[/] [cyan]{Markup.Escape(f.Value?.ToString() ?? string.Empty)}[/]"
                                )
                        );
                    }
                }
                catch
                {
                    payloadStr = string.Empty;
                }
            }

            // Append staleness badges to payload line
            if (isSlotDead)
            {
                payloadStr += $" [bold red](DEAD {secSinceSlotAdvance:F1}s)[/]";
            }
            else if (isSlotStale)
            {
                payloadStr += $" [bold yellow](STALE {secSinceSlotAdvance:F1}s)[/]";
            }
            else if (string.IsNullOrWhiteSpace(payloadStr))
            {
                payloadStr = $"[dim]Raw TS: {rec.Frame.TimestampNs}[/]";
            }

            bool isRowSelected = isFocused && state.SelectedMetricIndex == i;
            string prefix = isRowSelected ? "[bold yellow]>[/] " : "  ";

            string nameMarkup =
                isSlotDead ? $"[dim strike]{Markup.Escape(structName)}[/]"
                : isRowSelected ? $"[bold yellow]{Markup.Escape(structName)}[/]"
                : $"[bold white]{Markup.Escape(structName)}[/]";

            string senderMarkup = isSlotDead
                ? $"[dim]N{rec.NodeId:D2}:H{highwayId:D2}[/]"
                : $"[cyan]N{rec.NodeId:D2}[/]:[yellow]H{highwayId:D2}[/]";

            table.AddRow(
                $"{prefix}{nameMarkup}",
                senderMarkup,
                $"[dim]{rec.Frame.PayloadSize}B[/]",
                payloadStr
            );
        }

        return CreateMetricsPanelContainer(
            table,
            isFocused,
            state.MetricPageIndex + 1,
            totalPages,
            totalItems
        );
    }

    private static Panel CreateMetricsPanelContainer(
        Table table,
        bool isFocused,
        int currentPage,
        int totalPages,
        int totalItems
    )
    {
        string title =
            totalItems > 0
                ? $"[bold aqua]Engine Telemetry Vitals (METR)[/] [dim]• Page [bold white]{currentPage}[/]/[bold white]{totalPages}[/] ({totalItems} items) • [[Enter]] Inspect[/]"
                : "[bold aqua]Engine Telemetry Vitals (METR)[/]";

        if (isFocused)
        {
            title = $"[bold yellow]●[/] {title}";
        }

        return new Panel(table)
        {
            Header = new PanelHeader(title),
            Border = isFocused ? BoxBorder.Heavy : BoxBorder.Rounded,
            BorderStyle = isFocused ? FocusedBorderStyle : UnfocusedBorderStyle,
            Padding = new Padding(1, 0, 1, 0),
            Expand = true,
        };
    }

    public static Panel BuildEventsPanel(CockpitState state, int displayCapacity)
    {
        bool isFocused = state.FocusedPanel == CockpitPanel.Events;
        var table = new Table().Border(TableBorder.None).HideHeaders().Expand();
        table.AddColumn(new TableColumn("Event"));

        if (state.EventLog.Count == 0)
        {
            table.AddRow("[dim]Listening for live diagnostic events...[/]");
        }
        else
        {
            int total = state.EventLog.Count;
            int maxOffset = Math.Max(0, total - displayCapacity);
            state.EventScrollOffset = Math.Clamp(state.EventScrollOffset, 0, maxOffset);

            int endIdx = total - state.EventScrollOffset;
            int startIdx = Math.Max(0, endIdx - displayCapacity);

            for (int i = startIdx; i < endIdx; i++)
            {
                table.AddRow(state.EventLog[i]);
            }
        }

        string headerText =
            state.EventScrollOffset > 0
                ? $"[bold aqua]Cluster Events (EVNT)[/] [bold yellow](SCROLLED +{state.EventScrollOffset} • [[End]] Tail)[/]"
                : "[bold aqua]Recent Cluster Events (EVNT)[/] [dim]• Live Stream[/]";

        if (isFocused)
        {
            headerText = $"[bold yellow]●[/] {headerText}";
        }

        return new Panel(table)
        {
            Header = new PanelHeader(headerText),
            Border = isFocused ? BoxBorder.Heavy : BoxBorder.Rounded,
            BorderStyle = isFocused ? FocusedBorderStyle : UnfocusedBorderStyle,
            Padding = new Padding(1, 0, 1, 0),
            Expand = true,
        };
    }

    public static Panel BuildMetricDetailModal(MetricRecord rec, SchemaRepository? schema)
    {
        var layout = new Grid().Expand();
        layout.AddColumn(new GridColumn());

        string structName = $"0x{rec.MetricTypeId:X4}";
        if (schema != null && schema.TryGetMetric(rec.MetricTypeId, out var def) && def != null)
        {
            structName = def.StructName ?? structName;
        }

        layout.AddRow(
            $"[bold yellow]Type:[/] [bold white]{Markup.Escape(structName)}[/] (0x{rec.MetricTypeId:X4})   [bold yellow]Node:[/] N{rec.NodeId:D2}   [bold yellow]Highway:[/] H{rec.Frame.HighwayId:D2}"
        );
        layout.AddRow(
            $"[bold yellow]Timestamp:[/] {rec.Frame.TimestampNs:N0} ns   [bold yellow]Payload Size:[/] {rec.Frame.PayloadSize} bytes"
        );
        layout.AddRow(new Rule("[dim]Decoded Fields[/]"));

        MetricSnapshotFrame frame = rec.Frame;
        var payloadSpan = new ReadOnlySpan<byte>(&frame.Payload[0], 64);

        var fieldsTable = new Table().Border(TableBorder.Simple).Expand();
        fieldsTable.AddColumn("Field");
        fieldsTable.AddColumn("Type");
        fieldsTable.AddColumn("Value");

        bool hasFields = false;
        if (
            schema != null
            && schema.TryUnpackMetricFields(rec.MetricTypeId, payloadSpan, out var fields)
            && fields != null
        )
        {
            foreach (var kvp in fields)
            {
                hasFields = true;
                fieldsTable.AddRow(
                    $"[silver]{Markup.Escape(kvp.Key)}[/]",
                    "[dim]Primitive[/]",
                    $"[bold cyan]{Markup.Escape(kvp.Value?.ToString() ?? "null")}[/]"
                );
            }
        }

        if (!hasFields)
        {
            fieldsTable.AddRow("[dim]No schema definition found for metric type[/]", "-", "-");
        }

        layout.AddRow(fieldsTable);
        layout.AddRow(new Rule("[dim]Raw Payload Memory Hex (64 Bytes)[/]"));

        var hexLines = new List<string>();
        for (int line = 0; line < 4; line++)
        {
            int offset = line * 16;
            string hexPart = string.Empty;
            string asciiPart = string.Empty;

            for (int b = 0; b < 16; b++)
            {
                byte val = payloadSpan[offset + b];
                hexPart += $"{val:X2} ";
                asciiPart += (val >= 32 && val <= 126) ? (char)val : '.';
            }

            hexLines.Add(
                $"[dim]{offset:X4}:[/]  [cyan]{hexPart}[/] [dim]|{Markup.Escape(asciiPart)}|[/]"
            );
        }

        layout.AddRow(string.Join("\n", hexLines));
        layout.AddRow(
            new Rule(
                "[dim]Press [bold white][[Esc]][/] or [bold white][[Enter]][/] to return to cockpit[/]"
            )
        );

        return new Panel(layout)
        {
            Header = new PanelHeader(
                $"[bold yellow]● Metric Inspection: {Markup.Escape(structName)}[/]"
            ),
            Border = BoxBorder.Heavy,
            BorderStyle = FocusedBorderStyle,
            Padding = new Padding(2, 1, 2, 1),
            Expand = true,
        };
    }

    public static string FormatRollingEvent(
        in EventEnvelope env,
        SchemaRepository? schema,
        int panelWidth
    )
    {
        string levelChar = ((DiagnosticLevel)env.Level).ToString()[..1].ToUpperInvariant();
        string badge = Markup.Escape($"[{levelChar}]");

        string levelMarkup = (DiagnosticLevel)env.Level switch
        {
            DiagnosticLevel.Critical => $"[bold magenta]{badge}[/]",
            DiagnosticLevel.Error => $"[bold red]{badge}[/]",
            DiagnosticLevel.Warning => $"[bold yellow]{badge}[/]",
            DiagnosticLevel.Info => $"[bold green]{badge}[/]",
            DiagnosticLevel.Debug => $"[bold blue]{badge}[/]",
            _ => $"[dim]{badge}[/]",
        };

        string eventName = $"TID:{env.TemplateId}";
        string payloadText = $"0x{env.Arg0:X} 0x{env.Arg1:X}";

        if (schema != null && schema.TryGetEvent(env.TemplateId, out var evtDef) && evtDef != null)
        {
            eventName = evtDef.MethodName ?? eventName;
            try
            {
                payloadText = schema.FormatEvent(env.TemplateId, env.Arg0, env.Arg1) ?? payloadText;
            }
            catch
            {
                payloadText = $"0x{env.Arg0:X} 0x{env.Arg1:X}";
            }
        }

        int maxPayloadWidth = Math.Max(12, panelWidth - 34);
        if (payloadText.Length > maxPayloadWidth && maxPayloadWidth > 3)
        {
            payloadText = string.Concat(payloadText.AsSpan(0, maxPayloadWidth - 3), "...");
        }

        return $"{levelMarkup} [dim]N{env.NodeId:D2}:H{env.HighwayId:D2}[/] [bold aqua]{Markup.Escape(eventName), -18}[/] [silver]{Markup.Escape(payloadText)}[/]";
    }
}
